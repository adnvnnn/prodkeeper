using ProdKeeper.Core;

namespace ProdKeeper;

public sealed class GitPage : WorkspaceView
{
    private readonly List<Button> actions = [];
    private readonly List<Button> tabs = [];
    private readonly Label output = new() { FontFamily = "Consolas" };
    private readonly Label heading = new() { FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center };
    private readonly Button cancel = new() { Text = "Cancel", IsVisible = false };
    private readonly View branches;
    private readonly View tags;
    private readonly View progress;
    private readonly View mergePanel;
    private readonly Picker conflicts = new();
    private readonly Label mergeHint = WorkspaceStyle.ResultLabel("warn", "");
    private readonly Button openFile = new() { Text = "Open in Notepad" };
    private readonly Button resolve;
    private readonly Button finish;
    private string mergeRoot = "";
    private readonly string directory;
    private CancellationTokenSource? active;

    public GitPage(ContentPage host, string directory) : base(host)
    {
        this.directory = directory;
        cancel.Clicked += (_, _) => active?.Cancel();

        Button ActionButton(string command, string? field = null, string? caption = null)
        {
            var button = new Button { Text = caption ?? command };
            if (command is "Delete merged branch" or "Abort merge")
                button.Style = WorkspaceStyle.Get("DangerButton");
            button.Clicked += async (_, _) =>
            {
                if (active is not null)
                    return;
                var name = "";
                if (command == "Mark resolved")
                {
                    if (conflicts.SelectedItem is not string path)
                        return;
                    name = path;
                }
                if (field is not null)
                {
                    var value = await PromptAsync(command, field, command == "Create branch" ? "Create" : "Continue",
                        text => GitStatus.ReferenceError(text.Trim()));
                    if (!IsLoaded || string.IsNullOrWhiteSpace(value))
                        return;
                    name = value.Trim();
                }
                await Execute(command, name, command is not ("Fetch" or "Create branch"));
            };
            actions.Add(button);
            return button;
        }

        foreach (var view in new[] { "Status", "Branches", "Recent commits", "Tags" })
        {
            var tab = new Button { Text = view };
            tab.Clicked += async (_, _) => await Execute(view, "", false, notify: false);
            tabs.Add(tab);
            actions.Add(tab);
        }

        var create = ActionButton("Create branch", "Branch name", "+ New branch");
        create.Style = WorkspaceStyle.Get("PrimaryButton");
        branches = WorkspaceStyle.Actions(
            ActionButton("Switch branch"),
            ActionButton("Track remote branch"),
            ActionButton("Merge branch"),
            ActionButton("Delete merged branch"));
        resolve = ActionButton("Mark resolved");
        finish = ActionButton("Finish merge");
        resolve.Style = finish.Style = WorkspaceStyle.Get("PrimaryButton");
        openFile.Clicked += (_, _) => OpenConflict();
        actions.Add(openFile);
        mergePanel = WorkspaceStyle.Section("Merge in progress", mergeHint,
            WorkspaceStyle.Field(conflicts, "Conflicted file"),
            WorkspaceStyle.Actions(openFile, resolve, finish, ActionButton("Abort merge")));
        mergePanel.IsVisible = false;
        tags = WorkspaceStyle.Actions(ActionButton("Create tag", "Tag name"), ActionButton("Push tag", "Tag name"));
        var commit = new Button { Text = "Commit selected…" };
        commit.Clicked += async (_, _) => await OpenCommit();
        actions.Add(commit);
        mergePanel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsVisible))
                commit.IsVisible = !mergePanel.IsVisible;
        };
        SelectView("Status");

        var repository = new VerticalStackLayout
        {
            Spacing = 4,
            Children =
            {
                new Label { Text = "Repository", FontAttributes = FontAttributes.Bold },
                WorkspaceStyle.Caption(directory, 13)
            }
        };
        progress = WorkspaceStyle.Toolbar(heading, cancel, embedded: true);
        progress.IsVisible = false;
        Content = WorkspaceStyle.Stack(
            WorkspaceStyle.Toolbar(repository, WorkspaceStyle.Actions(
                ActionButton("Fetch"), ActionButton("Pull"), ActionButton("Push"), commit, create)),
            mergePanel,
            WorkspaceStyle.Section("", WorkspaceStyle.Tabs(tabs.ToArray()), WorkspaceStyle.Divider(),
                branches, tags, progress, WorkspaceStyle.Output(output)));
        Loaded += async (_, _) =>
        {
            if (active is null)
                await Execute("Status", "", false, notify: false);
        };
    }

    private async Task OpenCommit()
    {
        if (active is not null)
            return;
        using var request = new CancellationTokenSource();
        active = request;
        try
        {
            var selection = await GitSelection.Load(directory, request.Token);
            if (!IsLoaded || request.IsCancellationRequested)
                return;
            ShowCommit(selection);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { WorkspaceStyle.SetOutput(output, error.Message, true); }
        finally { active = null; }
    }

    private void ShowCommit(GitSelection selection)
    {
        var files = new Picker { ItemsSource = selection.Files.Select(f => f.Label).ToArray() };
        var preview = new VerticalStackLayout { Spacing = 6 };
        var message = new Entry();
        var submit = new Button { Text = "Commit" };
        var summary = WorkspaceStyle.Caption("No changes selected");
        var closed = false;

        void UpdateSummary()
        {
            var included = selection.Files.Where(f => f.Selected.Count > 0)
                .Select(f => $"{f.Path} ({f.Selected.Count}/{f.Parts.Length})").ToArray();
            summary.Text = included.Length == 0 ? "No changes selected" : string.Join("\n", included);
            submit.IsEnabled = included.Length > 0;
        }

        files.SelectedIndexChanged += async (_, _) =>
        {
            var index = files.SelectedIndex;
            preview.Children.Clear();
            FormError.Text = "";
            if (index < 0)
                return;
            var file = selection.Files[index];
            try
            {
                await selection.Preview(file, default);
                if (closed || files.SelectedIndex != index)
                    return;
                var boxes = new List<CheckBox>();
                if (file.Parts.Length > 1)
                    preview.Add(WorkspaceStyle.Actions(
                        CommandButton("Select file", () => boxes.ForEach(b => b.IsChecked = true)),
                        CommandButton("Clear file", () => boxes.ForEach(b => b.IsChecked = false))));
                for (var i = 0; i < file.Parts.Length; i++)
                {
                    var part = i;
                    var title = file.Parts.Length == 1 ? "Include file" : $"Include change {i + 1}";
                    var box = new CheckBox { IsChecked = file.Selected.Contains(i) };
                    boxes.Add(box);
                    SemanticProperties.SetDescription(box, title);
                    box.CheckedChanged += (_, e) =>
                    {
                        if (e.Value) file.Selected.Add(part);
                        else file.Selected.Remove(part);
                        UpdateSummary();
                    };
                    preview.Add(WorkspaceStyle.Actions(box, new Label { Text = title, VerticalOptions = LayoutOptions.Center }));
                    var text = file.Parts[i];
                    if (text.Contains("\nGIT binary patch\n", StringComparison.Ordinal))
                        text = "Binary file";
                    if (text.Length > 8000)
                        text = text[..8000] + "\n… Preview truncated. Selection includes the full change.";
                    preview.Add(WorkspaceStyle.Output(new Label { FontFamily = "Consolas", Text = text }));
                }
            }
            catch (Exception error) { if (!closed && files.SelectedIndex == index) ShowError(error); }
        };
        var errorLabel = new Label { Style = WorkspaceStyle.Get("DialogMessage"), Text = "" };
        var form = WorkspaceStyle.Stack(WorkspaceStyle.Field(files, "Changed file"),
            WorkspaceStyle.Caption("Select changes across files. For staged files, only staged changes are shown."),
            WorkspaceStyle.Field(message, "Commit message"), summary, errorLabel, EditorFooter(submit), preview);
        submit.Clicked += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(message.Text))
            {
                WorkspaceStyle.FieldError(message, "Enter a commit message.");
                return;
            }
            var host = (MainPage)Host;
            errorLabel.Text = "";
            host.SetEditorBusy(true);
            submit.Text = "Committing…";
            try
            {
                await selection.Commit(message.Text.Trim(), default);
            }
            catch (Exception error)
            {
                errorLabel.Text = error.Message;
                return;
            }
            finally
            {
                submit.Text = "Commit";
                host.SetEditorBusy(false);
            }
            if (closed || !IsLoaded)
                return;
            closed = true;
            FinishEdit();
            host.ShowToast("Selected changes committed.", "ok");
            await Execute("Status", "", false, notify: false);
        };
        UpdateSummary();
        Edit("Commit selected changes", form, () => closed = true);
        files.SelectedIndex = 0;
    }

    private void OpenConflict()
    {
        if (conflicts.SelectedItem is not string file)
            return;
        try
        {
            var path = Path.Combine(mergeRoot, file);
            if (!File.Exists(path))
                throw new IOException("File missing. Restore it or mark the deletion as resolved.");
            using var editor = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "notepad.exe")) { ArgumentList = { path } });
        }
        catch (Exception error) { WorkspaceStyle.SetOutput(output, error.Message, failed: true); }
    }

    private async Task RefreshMergeAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var merge = await GitStatus.ReadMergeAsync(directory, timeout.Token);
            mergePanel.IsVisible = merge is not null;
            if (merge is null)
                return;
            mergeRoot = merge.Root;
            var files = merge.Conflicts;
            var selected = conflicts.SelectedItem as string;
            conflicts.ItemsSource = files;
            conflicts.SelectedIndex = files.Length == 0 ? -1 : Math.Max(0, Array.IndexOf(files, selected));
            conflicts.IsVisible = openFile.IsVisible = resolve.IsVisible = files.Length > 0;
            finish.IsVisible = files.Length == 0;
            mergeHint.Text = files.Length == 0
                ? "No conflicts left. Review staged changes in Status before finishing."
                : $"{files.Length} unresolved. Edit and save each file, then mark it resolved.";
        }
        catch (Exception error)
        {
            mergePanel.IsVisible = false;
            WorkspaceStyle.SetOutput(output, $"{output.Text}\nCould not check merge state. {error.Message}", failed: true);
        }
    }

    private async Task<(string Reference, string Display, string? Destination)?> ChooseBranch(string command, CancellationToken token)
    {
        var refs = await GitStatus.RunAsync(directory, "Branch choices", "", token);
        if (!IsLoaded || token.IsCancellationRequested)
            return null;

        // HEAD marks the current branch with '*'. Symbolic refs such as origin/HEAD
        // have a target before the tab and must not be offered as branches.
        var choices = new Dictionary<string, string>(StringComparer.Ordinal);
        string? destination = null;
        const string currentPrefix = "*\trefs/heads/";
        foreach (var line in refs.Split('\n'))
        {
            if (line.StartsWith(currentPrefix, StringComparison.Ordinal))
                destination = line[currentPrefix.Length..].TrimEnd('\r');
            if (!line.StartsWith(" \t", StringComparison.Ordinal))
                continue;
            var reference = line[2..].TrimEnd('\r');
            var remote = reference.StartsWith("refs/remotes/", StringComparison.Ordinal);
            if (command != "Merge branch" && remote != (command == "Track remote branch"))
                continue;
            var prefix = remote ? "refs/remotes/" : "refs/heads/";
            var name = reference[prefix.Length..];
            if (command == "Merge branch")
                choices.Add($"{name} ({(remote ? "remote" : "local")})", reference);
            else
                choices.Add(name, name);
        }
        if (command == "Merge branch" && destination is null)
            throw new InvalidOperationException("Switch to the local branch that should receive the changes first.");
        if (choices.Count == 0)
            throw new InvalidOperationException(command == "Track remote branch"
                ? "No remote branches found. Run Fetch first." : "No other branches available.");

        var label = command switch
        {
            "Track remote branch" => "Remote branch",
            "Merge branch" => "Source branch (merge from)",
            _ => "Local branch"
        };
        var merge = command == "Merge branch";
        string MergeHint(string? source) => source is null
            ? $"Your current branch “{destination}” will receive the changes."
            : $"Merge changes from {source} into “{destination}”. The source branch stays unchanged.";
        var selected = await ((MainPage)Host).PromptFieldAsync(
            merge ? $"Merge into {destination}" : command, label, merge ? "Review merge" : "Continue",
            value => value.Length == 0 ? "Select a branch." : null, choices.Keys.ToArray(), merge ? MergeHint : null);
        return selected is null ? null : (choices[selected], selected, merge ? destination : null);
    }

    private void SelectView(string view)
    {
        branches.IsVisible = view == "Branches";
        tags.IsVisible = view == "Tags";
        WorkspaceStyle.SelectTab(tabs, tabs.First(tab => tab.Text == view));
    }

    internal override void Deactivate()
    {
        active?.Cancel();
    }

    private async Task Execute(string command, string name, bool confirm, bool notify = true)
    {
        void Report(string result, string status)
        {
            if (notify && IsLoaded)
                ((MainPage)Host).ShowToast($"Git · {command}: {result}", status);
        }
        if (active is not null)
            return;
        using var request = new CancellationTokenSource();
        active = request;
        conflicts.IsEnabled = false;
        foreach (var button in actions)
            button.IsEnabled = false;
        try
        {
            string? destination = null;
            var source = "";
            if (command is "Switch branch" or "Track remote branch" or "Merge branch" or "Delete merged branch")
            {
                var selected = await ChooseBranch(command, request.Token);
                if (selected is null || !IsLoaded || request.IsCancellationRequested)
                    return;
                (name, source, destination) = selected.Value;
            }
            var target = name.Length == 0 ? "" : $" ({name})";
            var message = command switch
            {
                "Merge branch" => $"Merge changes from {source} into your current branch “{destination}”?\n\nThis updates your local repository only. Use Push to publish the result.",
                "Abort merge" => "Abort this merge? Changes made while resolving conflicts may be lost.",
                "Finish merge" => "Commit all staged changes using the current merge message?",
                "Mark resolved" => File.Exists(Path.Combine(mergeRoot, name))
                    ? $"Stage all saved changes in {name} and mark it resolved?"
                    : $"Stage the deletion of {name} and mark it resolved?",
                _ => $"Run {command}{target} in {directory}?"
            };
            if (confirm &&
                !await ShowAlertAsync(command, message, destination is null ? "Continue" : "Merge", "Cancel"))
                return;
            request.Token.ThrowIfCancellationRequested();
            if (destination is not null &&
                await GitStatus.RunAsync(directory, "Current branch", "", request.Token) != destination)
                throw new InvalidOperationException("The current branch changed. Reopen Merge branch to review the destination.");
            if (tabs.Any(tab => tab.Text == command))
                SelectView(command);
            heading.Text = command + "…";
            progress.IsVisible = true;
            cancel.IsVisible = true;
            output.Text = "";
            var result = await GitStatus.RunAsync(directory, command, name, request.Token);
            WorkspaceStyle.SetOutput(output, result.Length == 0 ? "Completed." : result);
            Report("success", "ok");
        }
        catch (OperationCanceledException)
        {
            WorkspaceStyle.SetOutput(output, request.IsCancellationRequested ? "Canceled." : "Git operation timed out.",
                !request.IsCancellationRequested);
            Report(output.Text, request.IsCancellationRequested ? "cancel" : "fail");
        }
        catch (Exception error)
        {
            WorkspaceStyle.SetOutput(output, error.Message, failed: true);
            Report("failed", "fail");
        }
        finally
        {
            if (cancel.IsVisible)
            {
                cancel.IsVisible = false;
                if (IsLoaded)
                    await RefreshMergeAsync();
                heading.Text = command;
                progress.IsVisible = !tabs.Any(tab => tab.Text == command);
            }
            active = null;
            conflicts.IsEnabled = true;
            foreach (var button in actions)
                button.IsEnabled = true;
        }
    }
}
