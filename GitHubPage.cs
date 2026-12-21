using System.Text.Json.Nodes;
using ProdKeeper.Core;

namespace ProdKeeper;

public sealed class GitHubPage : WorkspaceView
{
    private static readonly string[] Actions =
    [
        "List workflow runs", "List workflows", "List pull requests", "Rerun workflow", "Rerun failed jobs",
        "Cancel workflow", "Dispatch workflow", "Create pull request", "Review pull request",
        "Merge pull request", "Publish GitHub release"
    ];

    private readonly EncryptedProfile profile;
    private readonly string projectId;
    private readonly Entry repository = new() { Placeholder = "GitHub repository (owner/name)" };
    private readonly Picker token = new() { Title = "Vault token" };
    private readonly Picker action = new() { Title = "GitHub action", ItemsSource = Actions };
    private readonly Entry number = new() { Placeholder = "Run ID, workflow ID, or pull request number", Keyboard = Keyboard.Numeric };
    private readonly Entry head = new() { Placeholder = "Branch or tag" };
    private readonly Entry detail = new();
    private readonly Entry title = new() { Placeholder = "Title" };
    private readonly Editor body = new() { Placeholder = "Description, comment, or release notes", MinimumHeightRequest = 80 };
    private readonly CheckBox option = new();
    private readonly Label optionText = new();
    private readonly Label output = new() { FontFamily = "Consolas" };
    private readonly Button save = new() { Text = "Save repository settings" };
    private readonly Button run = new() { Text = "Run" };
    private CancellationTokenSource? active;

    public GitHubPage(ContentPage host, EncryptedProfile profile, string projectId, bool releases) : base(host)
    {
        this.profile = profile;
        this.projectId = projectId;
        var project = Project(profile.ReadProjects());
        var previous = project["ci"] as JsonObject ?? new JsonObject();
        repository.Text = ProjectOperations.Text(previous, "repo");
        var choices = new List<TokenChoice> { new("", "Public access") };
        var existingId = ProjectOperations.Text(previous, "tokenId");
        var entries = profile.ReadVault()["entries"] as JsonArray ?? [];
        foreach (var item in entries.OfType<JsonObject>())
        {
            var owner = ProjectOperations.Text(item, "projectId");
            if (owner.Length != 0 && owner != projectId)
                continue;
            var id = ProjectOperations.Text(item, "id");
            if (id.Length != 0 && (id == existingId || ProjectOperations.Text(item, "kind") == "api"))
                choices.Add(new(id, ProjectOperations.Text(item, "label", id)));
        }
        if (existingId.Length != 0 && choices.All(choice => choice.Id != existingId))
            choices.Add(new(existingId, "Unavailable vault token"));
        token.ItemsSource = choices;
        token.SelectedItem = choices.Find(choice => choice.Id == existingId);
        save.Clicked += (_, _) => Save();
        action.ItemsSource = releases ? Actions[10..] : Actions[..10];
        action.IsVisible = !releases;
        action.SelectedIndexChanged += (_, _) => UpdateFields();
        action.SelectedIndex = 0;
        run.Clicked += OnRun;

        run.Style = WorkspaceStyle.Get("PrimaryButton");
        var settings = WorkspaceStyle.Stack(repository, token, WorkspaceStyle.Actions(save));
        var inputs = WorkspaceStyle.Stack(number, head, detail, title, body,
            WorkspaceStyle.Actions(option, optionText), WorkspaceStyle.Actions(run));
        var configure = CommandButton("Repository settings", () =>
        {
            var previousName = repository.Text;
            var previousToken = token.SelectedIndex;
            Edit("Repository settings", settings, () =>
            {
                repository.Text = previousName;
                token.SelectedIndex = previousToken;
            });
        });
        var proceed = CommandButton(releases ? "Prepare release" : "Continue", () =>
        {
            if (active is not null || action.SelectedItem is not string command)
                return;
            if (number.IsVisible || head.IsVisible || detail.IsVisible || title.IsVisible || body.IsVisible)
            {
                var original = (number.Text, head.Text, detail.Text, title.Text, body.Text, option.IsChecked);
                Edit(command, inputs, () =>
                    (number.Text, head.Text, detail.Text, title.Text, body.Text, option.IsChecked) = original);
            }
            else
                OnRun(null, EventArgs.Empty);
        });
        proceed.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled), source: run));
        configure.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled), source: save));
        proceed.Style = WorkspaceStyle.Get("PrimaryButton");
        Content = WorkspaceStyle.Stack(
            WorkspaceStyle.Section(releases ? "Publish GitHub release" : "GitHub Actions and pull requests",
                action, WorkspaceStyle.Actions(proceed, configure)),
            WorkspaceStyle.Output(output));
    }

    private JsonObject Project(JsonObject data) =>
        data["projects"]!.AsArray().OfType<JsonObject>().First(item => ProjectOperations.Text(item, "id") == projectId);

    private void Save()
    {
        try
        {
            var repo = repository.Text?.Trim() ?? "";
            if (repo.Length != 0)
                _ = new GitHubRepository(repo, "");
            var data = profile.ReadProjects();
            var project = Project(data);
            var settings = (JsonObject)(project["ci"] ??= new JsonObject());
            settings["repo"] = repo;
            settings["tokenId"] = (token.SelectedItem as TokenChoice)?.Id ?? "";
            profile.SaveProjects(data);
            FinishEdit();
            output.Text = "Repository settings saved.";
        }
        catch (Exception error) { ShowError(error); }
    }

    private void UpdateFields()
    {
        var index = Array.IndexOf(Actions, action.SelectedItem as string);
        number.IsVisible = index is >= 3 and <= 6 or 8 or 9;
        head.IsVisible = index is 0 or 6 or 7 or 10;
        head.Placeholder = index switch { 0 => "Filter by branch (optional)", 10 => "Existing Git tag", _ => "Branch" };
        detail.IsVisible = index is 7 or 8 or 9;
        detail.Placeholder = index switch { 7 => "Base branch", 8 => "APPROVE, REQUEST_CHANGES, or COMMENT", _ => "Merge method (merge, squash, rebase)" };
        title.IsVisible = index is 7 or 10;
        body.IsVisible = index is 7 or 8 or 10;
        option.IsVisible = optionText.IsVisible = index is 7 or 10;
        optionText.Text = index == 7 ? "Draft pull request" : "Prerelease";
        option.IsChecked = false;
    }

    internal override void Deactivate()
    {
        active?.Cancel();
    }

    private async void OnRun(object? sender, EventArgs e)
    {
        if (active is not null || action.SelectedItem is not string command)
            return;
        if (sender == run) FinishEdit();
        using var request = new CancellationTokenSource();
        active = request;
        run.IsEnabled = action.IsEnabled = save.IsEnabled = false;
        try
        {
            var repo = repository.Text?.Trim() ?? "";
            var tokenId = (token.SelectedItem as TokenChoice)?.Id ?? "";
            var secret = "";
            if (tokenId.Length != 0)
            {
                var entries = profile.ReadVault()["entries"]!.AsArray().OfType<JsonObject>();
                var entry = entries.FirstOrDefault(item => ProjectOperations.Text(item, "id") == tokenId &&
                    ProjectOperations.Text(item, "projectId") is var owner && (owner.Length == 0 || owner == projectId));
                secret = entry is null ? "" : ProjectOperations.Text(entry, "secret");
                if (secret.Length == 0)
                    throw new InvalidOperationException("The selected vault token is unavailable.");
            }
            var api = new GitHubRepository(repo, secret);
            var index = Array.IndexOf(Actions, command);
            var id = long.TryParse(number.Text, out var parsed) ? parsed : 0;
            var reference = head.Text?.Trim() ?? "";
            var argument = detail.Text?.Trim() ?? "";
            var name = title.Text?.Trim() ?? "";
            var notes = body.Text ?? "";
            var flag = option.IsChecked;
            if (index >= 3 && !await Host.DisplayAlertAsync(command, $"Apply this action to {repo}?", "Continue", "Cancel"))
                return;
            request.Token.ThrowIfCancellationRequested();

            var result = index switch
            {
                0 => await api.RunsAsync(reference, request.Token),
                1 => await api.WorkflowsAsync(request.Token),
                2 => await api.PullRequestsAsync(request.Token),
                3 or 4 or 5 => await api.ChangeRunAsync(id, command, request.Token),
                6 => await api.DispatchAsync(id, reference, request.Token),
                7 => await api.CreatePullRequestAsync(name, reference, argument, notes, flag, request.Token),
                8 => await api.ReviewAsync(id, argument.ToUpperInvariant(), notes, request.Token),
                9 => await api.MergeAsync(id, argument.Length == 0 ? "squash" : argument, request.Token),
                10 => await api.ReleaseAsync(reference, name, notes, flag, request.Token),
                _ => null
            };
            output.Text = index switch
            {
                0 => Describe(result?["workflow_runs"], "id", "name", "head_branch", "status", "conclusion"),
                1 => Describe(result?["workflows"], "id", "name", "state"),
                2 => Describe(result, "number", "title", "state", "html_url"),
                9 when (bool?)result?["merged"] != true => "GitHub did not merge the pull request.",
                _ => result?["html_url"]?.ToString() ?? "GitHub accepted the operation."
            };
        }
        catch (OperationCanceledException) { output.Text = "GitHub request canceled or timed out."; }
        catch (Exception error) { output.Text = error.Message; }
        finally
        {
            active = null;
            run.IsEnabled = action.IsEnabled = save.IsEnabled = true;
        }
    }

    private static string Describe(JsonNode? list, params string[] fields)
    {
        var rows = (list as JsonArray ?? []).OfType<JsonObject>()
            .Select(item => string.Join(" · ", fields.Select(field => ProjectOperations.Text(item, field)).Where(value => value.Length != 0)))
            .ToArray();
        return rows.Length == 0 ? "No results." : string.Join("\n", rows);
    }

    private sealed record TokenChoice(string Id, string Name)
    {
        public override string ToString() => Name;
    }
}
