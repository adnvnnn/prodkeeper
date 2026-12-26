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
    private readonly Label repositoryName = new() { FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.CharacterWrap };
    private readonly Label resultTitle = new() { FontAttributes = FontAttributes.Bold, IsVisible = false };
    private int selectedAction = -1;
    private readonly Dictionary<int, (string? Number, string? Head, string? Detail, string? Title, string? Body, bool Option)> drafts = [];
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
        UpdateRepositoryName();
        run.Clicked += OnRun;

        var settings = WorkspaceStyle.Stack(WorkspaceStyle.Field(repository, "GitHub repository"), WorkspaceStyle.Field(token), EditorFooter(save));
        var inputs = WorkspaceStyle.Stack(WorkspaceStyle.Field(number, numberCaption), WorkspaceStyle.Field(head, headCaption),
            WorkspaceStyle.Field(detail, detailCaption), WorkspaceStyle.Field(title, "Title"), WorkspaceStyle.Field(body, bodyCaption),
            WorkspaceStyle.Actions(option, optionText), EditorFooter(run));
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
        void OpenAction(int index)
        {
            if (active is not null) return;
            if (string.IsNullOrWhiteSpace(repository.Text))
            {
                OpenSettings();
                WorkspaceStyle.FieldError(repository, "Enter a GitHub repository as owner/name.");
                return;
            }
            if (selectedAction >= 0)
                drafts[selectedAction] = (number.Text, head.Text, detail.Text, title.Text, body.Text, option.IsChecked);
            selectedAction = index;
            UpdateFields(index);
            var original = drafts.GetValueOrDefault(index);
            (number.Text, head.Text, detail.Text, title.Text, body.Text, option.IsChecked) = original;
            if (index is 1 or 2)
            {
                OnRun(null, EventArgs.Empty);
                return;
            }
            run.Text = index == 0 ? "Show runs" : "Continue";
            Edit(Actions[index], inputs, () =>
                (number.Text, head.Text, detail.Text, title.Text, body.Text, option.IsChecked) = original);
        }
        Button ActionFor(int index, string? label = null)
        {
            var button = CommandButton(label ?? Actions[index], () => OpenAction(index));
            if (index == 5) button.Style = WorkspaceStyle.Get("DangerButton");
            button.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled), source: run));
            return button;
        }
        configure.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled), source: save));
        var primary = ActionFor(releases ? 10 : 0, releases ? "Prepare release" : "Workflow runs");
        primary.Style = WorkspaceStyle.Get("PrimaryButton");
        var access = WorkspaceStyle.Caption("", 13);
        access.SetBinding(Label.TextProperty, new Binding(nameof(Picker.SelectedItem), source: token));
        var content = WorkspaceStyle.Stack(WorkspaceStyle.Toolbar(
            new VerticalStackLayout { Spacing = 4, Children = { repositoryName, access } }, configure));
        if (releases)
        {
            content.Add(WorkspaceStyle.Section("Publish GitHub release",
                WorkspaceStyle.Caption("Prepare a release or prerelease from an existing Git tag. You can review the repository and tag before publishing."),
                WorkspaceStyle.Divider(), WorkspaceStyle.Actions(primary)));
        }
        else
        {
            var workflows = WorkspaceStyle.Actions(primary, ActionFor(1, "List workflows"), ActionFor(6),
                ActionFor(3), ActionFor(4), ActionFor(5));
            var list = ActionFor(2, "View pull requests");
            list.Style = WorkspaceStyle.Get("PrimaryButton");
            var pulls = WorkspaceStyle.Actions(list, ActionFor(7), ActionFor(8), ActionFor(9));
            Button[] tabs = [new() { Text = "Workflows" }, new() { Text = "Pull requests" }];
            void Select(Button tab)
            {
                WorkspaceStyle.SelectTab(tabs, tab);
                workflows.IsVisible = tab == tabs[0];
                pulls.IsVisible = tab == tabs[1];
                resultTitle.IsVisible = false;
                output.Text = "";
            }
            foreach (var tab in tabs)
            {
                tab.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled), source: run));
                tab.Clicked += (_, _) => { if (workflows.IsVisible != (tab == tabs[0])) Select(tab); };
            }
            Select(tabs[0]);
            content.Add(WorkspaceStyle.Section("", WorkspaceStyle.Tabs(tabs), WorkspaceStyle.Divider(), workflows, pulls));
        }
        content.Add(resultTitle);
        content.Add(WorkspaceStyle.Output(output));
        Content = content;
    }

    private void UpdateRepositoryName() =>
        repositoryName.Text = string.IsNullOrWhiteSpace(repository.Text) ? "No repository configured" : repository.Text.Trim();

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
            UpdateRepositoryName();
            drafts.Clear();
            selectedAction = -1;
            resultTitle.IsVisible = false;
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

    private void UpdateFields(int index)
    {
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
        if (active is not null || selectedAction < 0)
            return;
        var index = selectedAction;
        var command = Actions[index];
        void Report(string result, string status)
        {
            if (IsLoaded)
                ((MainPage)Host).ShowToast($"GitHub · {command}: {result}", status);
        }
        var editing = sender == run;
        if (editing && !ValidateInputs(index)) return;
        using var request = new CancellationTokenSource();
        active = request;
        run.IsEnabled = save.IsEnabled = false;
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

            var id = long.TryParse(number.Text, out var parsed) ? parsed : 0;
            var reference = head.Text?.Trim() ?? "";
            var argument = detail.Text?.Trim() ?? "";
            var name = title.Text?.Trim() ?? "";
            var notes = body.Text ?? "";
            var flag = option.IsChecked;
            var target = index switch
            {
                10 => $"{repo} · {(flag ? "Prerelease" : "Release")} · {reference}",
                6 => $"{repo} · Workflow {id} · {reference}",
                7 => $"{repo} · {reference} → {argument}",
                8 or 9 => $"{repo} · Pull request #{id}",
                _ => $"{repo} · Run {id}"
            };
            if (index >= 3 && !await ShowAlertAsync(command, target, index == 10 ? "Publish" : "Continue", "Cancel"))
                return;
            request.Token.ThrowIfCancellationRequested();
            if (editing)
            {
                FinishEdit();
                editing = false;
            }

            resultTitle.Text = command;
            resultTitle.IsVisible = true;
            WorkspaceStyle.SetOutput(output, "Loading…");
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
            if (!mergeFailed && index >= 3)
            {
                drafts.Remove(index);
                selectedAction = -1;
            }
            Report(mergeFailed ? "failed" : "success", mergeFailed ? "fail" : "ok");
        }
        catch (OperationCanceledException)
        {
            resultTitle.Text = command;
            resultTitle.IsVisible = true;
            WorkspaceStyle.SetOutput(output, request.IsCancellationRequested ? "GitHub request canceled." : "GitHub request timed out.",
                !request.IsCancellationRequested);
            Report(request.IsCancellationRequested ? "canceled" : "timed out", request.IsCancellationRequested ? "cancel" : "fail");
        }
        catch (Exception error)
        {
            if (editing) ShowError(error);
            resultTitle.Text = command;
            resultTitle.IsVisible = true;
            WorkspaceStyle.SetOutput(output, error.Message, failed: true);
            Report("failed", "fail");
        }
        finally
        {
            active = null;
            run.IsEnabled = save.IsEnabled = true;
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
