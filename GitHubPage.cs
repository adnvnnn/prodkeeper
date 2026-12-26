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
    private readonly Entry repository = new() { Placeholder = "owner/name" };
    private readonly Picker token = new() { Title = "Vault token" };
    private readonly Picker action = new() { Title = "GitHub action", ItemsSource = Actions };
    private readonly Entry number = new() { Keyboard = Keyboard.Numeric };
    private readonly Entry head = new();
    private readonly Entry detail = new();
    private readonly Label numberCaption = new();
    private readonly Label bodyCaption = new();
    private readonly Label headCaption = new();
    private readonly Label detailCaption = new();
    private readonly Entry title = new();
    private readonly Editor body = new() { MinimumHeightRequest = 80 };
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

        var settings = WorkspaceStyle.Stack(WorkspaceStyle.Field(repository, "GitHub repository"), WorkspaceStyle.Field(token), WorkspaceStyle.DialogAction(save));
        var inputs = WorkspaceStyle.Stack(WorkspaceStyle.Field(number, numberCaption), WorkspaceStyle.Field(head, headCaption),
            WorkspaceStyle.Field(detail, detailCaption), WorkspaceStyle.Field(title, "Title"), WorkspaceStyle.Field(body, bodyCaption),
            WorkspaceStyle.Actions(option, optionText), WorkspaceStyle.DialogAction(run));
        void OpenSettings()
        {
            var previousName = repository.Text;
            var previousToken = token.SelectedIndex;
            Edit("Repository settings", settings, () =>
            {
                repository.Text = previousName;
                token.SelectedIndex = previousToken;
            });
        }
        var configure = CommandButton("Repository settings", OpenSettings);
        var proceed = CommandButton(releases ? "Prepare release" : "Continue", () =>
        {
            if (active is not null || action.SelectedItem is not string command)
                return;
            if (string.IsNullOrWhiteSpace(repository.Text))
            {
                OpenSettings();
                WorkspaceStyle.FieldError(repository, "Enter a GitHub repository as owner/name.");
                return;
            }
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
                WorkspaceStyle.Field(action), WorkspaceStyle.Actions(proceed, configure)),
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
            if (token.SelectedItem is TokenChoice { Id.Length: > 0 } selected && TokenSecret(selected.Id).Length == 0)
            {
                WorkspaceStyle.FieldError(token, "The selected vault token is unavailable.");
                return;
            }
            settings["repo"] = repo;
            settings["tokenId"] = (token.SelectedItem as TokenChoice)?.Id ?? "";
            profile.SaveProjects(data);
            FinishEdit();
            output.Text = "";
            ((MainPage)Host).ShowToast("GitHub settings saved.");
        }
        catch (Exception error)
        {
            if (error is ArgumentException) WorkspaceStyle.FieldError(repository, error.Message);
            else ShowError(error);
            ((MainPage)Host).ShowToast("Could not save GitHub settings.", "fail");
        }
    }

    private string TokenSecret(string id)
    {
        var entries = profile.ReadVault()["entries"]!.AsArray().OfType<JsonObject>();
        var entry = entries.FirstOrDefault(item => ProjectOperations.Text(item, "id") == id &&
            ProjectOperations.Text(item, "projectId") is var owner && (owner.Length == 0 || owner == projectId));
        return entry is null ? "" : ProjectOperations.Text(entry, "secret");
    }

    private void UpdateFields()
    {
        var index = Array.IndexOf(Actions, action.SelectedItem as string);
        number.IsVisible = index is >= 3 and <= 6 or 8 or 9;
        numberCaption.Text = index switch { 6 => "Workflow ID", 8 or 9 => "Pull request number", _ => "Run ID" };
        bodyCaption.Text = index switch { 8 => "Review comment", 10 => "Release notes", _ => "Description" };
        head.IsVisible = index is 0 or 6 or 7 or 10;
        headCaption.Text = index switch { 0 => "Filter by branch (optional)", 10 => "Existing Git tag", _ => "Branch" };
        detail.IsVisible = index is 7 or 8 or 9;
        detailCaption.Text = index switch { 7 => "Base branch", 8 => "APPROVE, REQUEST_CHANGES, or COMMENT", _ => "Merge method (merge, squash, rebase)" };
        title.IsVisible = index is 7 or 10;
        body.IsVisible = index is 7 or 8 or 10;
        option.IsVisible = optionText.IsVisible = index is 7 or 10;
        optionText.Text = index == 7 ? "Draft pull request" : "Prerelease";
        option.IsChecked = false;
    }

    private bool ValidateInputs(int index)
    {
        var valid = true;
        void Reject(View field, string error)
        {
            WorkspaceStyle.FieldError(field, error);
            valid = false;
        }
        if (number.IsVisible && (!long.TryParse(number.Text, out var id) || id <= 0))
            Reject(number, "Enter a positive number.");
        if (index is 6 or 7 or 10 && !GitHubRepository.IsReference(head.Text?.Trim() ?? ""))
            Reject(head, "Enter a valid branch or tag.");
        var argument = detail.Text?.Trim() ?? "";
        if (index == 7)
        {
            if (!GitHubRepository.IsReference(argument)) Reject(detail, "Enter a valid base branch.");
            if ((title.Text?.Trim() ?? "").Length is 0 or > 250) Reject(title, "Enter a title up to 250 characters.");
        }
        if (index == 8)
        {
            var decision = argument.ToUpperInvariant();
            if (decision is not ("APPROVE" or "REQUEST_CHANGES" or "COMMENT"))
                Reject(detail, "Choose APPROVE, REQUEST_CHANGES or COMMENT.");
            else if (decision != "APPROVE" && string.IsNullOrWhiteSpace(body.Text))
                Reject(body, "Enter a review comment.");
        }
        if (index == 9 && argument is not ("" or "merge" or "squash" or "rebase"))
            Reject(detail, "Choose merge, squash or rebase.");
        return valid;
    }

    internal override void Deactivate()
    {
        active?.Cancel();
    }

    private async void OnRun(object? sender, EventArgs e)
    {
        if (active is not null || action.SelectedItem is not string command)
            return;
        void Report(string result, string status)
        {
            if (IsLoaded)
                ((MainPage)Host).ShowToast($"GitHub · {command}: {result}", status);
        }
        if (sender == run)
        {
            if (!ValidateInputs(Array.IndexOf(Actions, command))) return;
            FinishEdit();
        }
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
                secret = TokenSecret(tokenId);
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
            var mergeFailed = index == 9 && (bool?)result?["merged"] != true;
            WorkspaceStyle.SetOutput(output, index switch
            {
                0 => Describe(result?["workflow_runs"], "id", "name", "head_branch", "status", "conclusion"),
                1 => Describe(result?["workflows"], "id", "name", "state"),
                2 => Describe(result, "number", "title", "state", "html_url"),
                9 when mergeFailed => "GitHub did not merge the pull request.",
                _ => result?["html_url"]?.ToString() ?? "GitHub accepted the operation."
            }, mergeFailed);
            Report(mergeFailed ? "failed" : "success", mergeFailed ? "fail" : "ok");
        }
        catch (OperationCanceledException)
        {
            WorkspaceStyle.SetOutput(output, request.IsCancellationRequested ? "GitHub request canceled." : "GitHub request timed out.",
                !request.IsCancellationRequested);
            Report(request.IsCancellationRequested ? "canceled" : "timed out", request.IsCancellationRequested ? "cancel" : "fail");
        }
        catch (Exception error)
        {
            WorkspaceStyle.SetOutput(output, error.Message, failed: true);
            Report("failed", "fail");
        }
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
