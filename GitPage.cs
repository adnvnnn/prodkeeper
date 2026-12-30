using ProdKeeper.Core;

namespace ProdKeeper;

public sealed partial class GitPage : WorkspaceView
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
            commands[command] = button;
            if (command is "Delete merged branch" or "Abort merge")
                button.Style = WorkspaceStyle.Get("DangerButton");
            button.Clicked += async (_, _) =>
            {
                if (active is not null || preparing)
                    return;
                var name = "";
                if (command is "Abort merge" or "Finish merge")
                    name = operation;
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

        foreach (var view in new[] { "Status", "Branches", "Recent commits", "Stashes", "Tags" })
        {
            var tab = new Button { Text = view };
            tab.Clicked += async (_, _) =>
            {
                if (!preparing) await Execute(view, "", false, notify: false);
            };
            tabs.Add(tab);
            actions.Add(tab);
        }

        HeaderAction = ActionButton("Create branch", "Branch name", "+ New branch");
        HeaderAction.Style = WorkspaceStyle.Get("PrimaryButton");
        branches = WorkspaceStyle.Actions(
            ActionButton("Switch branch"),
            ActionButton("Track remote branch"),
            Tool("Compare branches", Compare),
            Tool("Rename branch", Rename),
            ActionButton("Merge branch"),
            ActionButton("Delete merged branch"));
        resolve = ActionButton("Mark resolved");
        finish = ActionButton("Finish merge");
        resolve.Style = finish.Style = WorkspaceStyle.Get("PrimaryButton");
        openFile.Clicked += (_, _) => OpenConflict();
        actions.Add(openFile);
        mergePanel = WorkspaceStyle.Section("", operationTitle, mergeHint,
            WorkspaceStyle.Field(conflicts, "Conflicted file"),
            WorkspaceStyle.Actions(Tool("Resolve conflicts", ResolveConflicts), openFile, resolve, finish, ActionButton("Abort merge")));
        mergePanel.IsVisible = false;
        tags = WorkspaceStyle.Actions(ActionButton("Create tag", "Tag name"), ActionButton("Push tag", "Tag name"));
        var commit = new Button { Text = "Commit…" };
        commit.Clicked += async (_, _) => await OpenCommit();
        actions.Add(commit);
        commands["Commit"] = commit;
        statusTools = WorkspaceStyle.Actions(Tool("Stash changes", Stash),
            Tool("Discard changes", Discard, true), Tool("Undo last commit", Undo, true));
        historyTools = WorkspaceStyle.Actions(Tool("View commit", History), Tool("Cherry-pick", () => HistoryAction("Cherry-pick")),
            Tool("Revert", () => HistoryAction("Revert")));
        stashTools = WorkspaceStyle.Actions(Tool("Save stash", Stash), Tool("View stash", () => StashAction("View stash")),
            Tool("Apply stash", () => StashAction("Apply stash")), Tool("Drop stash", () => StashAction("Drop stash"), true));
        mergePanel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsVisible))
                commit.IsVisible = !mergePanel.IsVisible;
        };
        SelectView("Status");

        var location = WorkspaceStyle.Caption(directory, 13);
        foreach (var label in new[] { repoTitle, location, tracking })
        {
            label.MaxLines = 1;
            label.LineBreakMode = LineBreakMode.MiddleTruncation;
        }
        ToolTipProperties.SetText(location, directory);
        var repository = new VerticalStackLayout
        {
            Spacing = 4,
            Children =
            {
                repoTitle, location, changed
            }
        };
        progress = WorkspaceStyle.Toolbar(heading, cancel, embedded: true);
        progress.IsVisible = false;
        Content = WorkspaceStyle.Stack(
            WorkspaceStyle.Section("",
                WorkspaceStyle.Toolbar(repository, WorkspaceStyle.Actions(
                    ActionButton("Fetch"), ActionButton("Pull"), ActionButton("Push"), commit), embedded: true),
                WorkspaceStyle.Divider(), TrackingRow()),
            mergePanel,
            WorkspaceStyle.Section("", WorkspaceStyle.Tabs(tabs.ToArray()), WorkspaceStyle.Divider(),
                statusTools, historyTools, stashTools, branches, tags, progress, WorkspaceStyle.Output(output), graph));
        Loaded += async (_, _) =>
        {
            observedWindow = Window;
            if (observedWindow != null) observedWindow.Activated += OnActivated;
            if (active is null)
                await Execute("Status", "", false, notify: false);
        };
        Unloaded += (_, _) =>
        {
            if (observedWindow != null) observedWindow.Activated -= OnActivated;
            observedWindow = null;
            Deactivate();
        };
    }

    private async Task OpenCommit()
    {
        if (active is not null || preparing)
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

    private static Label DiffPreview(string patch)
    {
        var label = new Label { FontFamily = "Consolas", FontSize = 12.5, LineBreakMode = LineBreakMode.CharacterWrap };
        if (patch.Contains("\nGIT binary patch\n", StringComparison.Ordinal))
            return WorkspaceStyle.Caption("Binary file · Whole file only");
        var diff = new FormattedString();
        var truncated = patch.Length > 8000;
        var inHunk = false;
        foreach (var line in patch[..Math.Min(8000, patch.Length)].TrimEnd('\n').Split('\n'))
        {
            var header = line.StartsWith("@@ ", StringComparison.Ordinal);
            inHunk |= header;
            if (!inHunk && (line.StartsWith("diff --git ") || line.StartsWith("index ") ||
                line.StartsWith("--- ") || line.StartsWith("+++ ")))
                continue;
            var span = new Span { Text = line + "\n", FontFamily = "Consolas", FontSize = 12.5 };
            if (inHunk && (line.StartsWith('+') || line.StartsWith('-')))
                WorkspaceStyle.ApplyStatusColor(span, Span.TextColorProperty, line.StartsWith('+') ? "ok" : "fail");
            else if (header)
                WorkspaceStyle.ApplyStatusColor(span, Span.TextColorProperty, "neutral");
            diff.Spans.Add(span);
        }
        if (truncated)
            diff.Spans.Add(new Span { Text = "… Preview shortened. The full change will be included." });
        label.FormattedText = diff;
        return label;
    }

    private void ShowCommit(GitSelection selection)
    {
        var files = selection.Files;
        var list = new VerticalStackLayout { Spacing = 2 };
        var preview = new VerticalStackLayout { Spacing = 8 };
        var fileScroll = new ScrollView { Content = list };
        var diffScroll = new ScrollView { Content = preview };
        var message = new Entry();
        var submit = new Button { Text = "Commit", IsEnabled = false };
        var summary = WorkspaceStyle.Caption("No files selected", 13);
        var all = new CheckBox { WidthRequest = 32, MinimumWidthRequest = 0 };
        var push = new CheckBox { WidthRequest = 32, MinimumWidthRequest = 0 };
        SemanticProperties.SetDescription(all, "All changes");
        var allLabel = new Label { Text = "All changes", FontSize = 13, VerticalOptions = LayoutOptions.Center };
        allLabel.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => all.IsChecked = !all.IsChecked) });
        var path = new Label { FontAttributes = FontAttributes.Bold, FontSize = 13, LineBreakMode = LineBreakMode.MiddleTruncation, MaxLines = 1 };
        var errorLabel = new Label { Style = WorkspaceStyle.Get("DialogMessage"), Text = "" };
        var rows = new List<Border>();
        var indicators = new List<Label>();
        var closed = false;
        var current = -1;
        var version = 0;

        void UpdateIndicator(int index)
        {
            var file = files[index];
            var selected = file.Selected.Count;
            indicators[index].Text = all.IsChecked || selected == file.Parts.Length && selected > 0
                ? "✓" : selected == 0 ? "" : $"{selected}/{file.Parts.Length}";
        }

        void UpdateSummary()
        {
            var count = all.IsChecked ? files.Length : files.Count(f => f.Selected.Count > 0);
            summary.Text = count == 1 ? "1 file selected" : $"{count} files selected";
            submit.IsEnabled = count > 0;
            submit.Text = push.IsChecked ? "Commit & push" : all.IsChecked ? "Commit all" : "Commit";
        }

        async Task SelectFile(int index)
        {
            var request = ++version;
            if (current >= 0)
                rows[current].BackgroundColor = Colors.Transparent;
            current = index;
            rows[index].SetAppThemeColor(BackgroundColorProperty, Color.FromArgb("#DBDEE4"), Color.FromArgb("#545457"));
            var file = files[index];
            path.Text = file.Path;
            ToolTipProperties.SetText(path, file.Path);
            preview.Clear();
            preview.Add(WorkspaceStyle.Caption("Loading changes…"));
            try
            {
                if (all.IsChecked)
                {
                    var patch = await selection.PreviewAll(file, default);
                    if (closed || request != version)
                        return;
                    preview.Clear();
                    preview.Add(WorkspaceStyle.Caption("Includes all saved changes, staged and unstaged."));
                    preview.Add(DiffPreview(patch));
                    if (diffScroll.IsLoaded)
                        await diffScroll.ScrollToAsync(0, 0, false);
                    return;
                }
                await selection.Preview(file, default);
                if (closed || request != version)
                    return;
                preview.Clear();
                var boxes = new List<CheckBox>();
                if (file.Parts.Length > 1)
                {
                    var toggle = CommandButton("Select file", () =>
                    {
                        var include = file.Selected.Count < file.Parts.Length;
                        foreach (var box in boxes)
                            box.IsChecked = include;
                    });
                    toggle.Style = WorkspaceStyle.Get("NavButton");
                    toggle.HorizontalOptions = LayoutOptions.Start;
                    toggle.Text = file.Selected.Count == file.Parts.Length ? "Clear file" : "Select file";
                    preview.Add(toggle);
                }
                for (var i = 0; i < file.Parts.Length; i++)
                {
                    var part = i;
                    var title = file.Parts.Length == 1 ? "Include file" : $"Change {i + 1} of {file.Parts.Length}";
                    var box = new CheckBox { WidthRequest = 32, MinimumWidthRequest = 0, IsChecked = file.Selected.Contains(i) };
                    boxes.Add(box);
                    SemanticProperties.SetDescription(box, title);
                    box.CheckedChanged += (_, e) =>
                    {
                        if (e.Value) file.Selected.Add(part);
                        else file.Selected.Remove(part);
                        UpdateIndicator(index);
                        UpdateSummary();
                        if (preview.Children[0] is Button toggle)
                            toggle.Text = file.Selected.Count == file.Parts.Length ? "Clear file" : "Select file";
                    };
                    if (i > 0)
                        preview.Add(WorkspaceStyle.Divider());
                    var caption = new Label { Text = title, FontAttributes = FontAttributes.Bold, FontSize = 13, VerticalOptions = LayoutOptions.Center };
                    caption.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => box.IsChecked = !box.IsChecked) });
                    preview.Add(new HorizontalStackLayout { Spacing = 4, Children = { box, caption } });
                    preview.Add(DiffPreview(file.Parts[i]));
                }
                if (diffScroll.IsLoaded)
                    await diffScroll.ScrollToAsync(0, 0, false);
            }
            catch (Exception error)
            {
                if (closed || request != version) return;
                preview.Clear();
                preview.Add(WorkspaceStyle.ResultLabel("fail", error.Message));
            }
        }

        for (var i = 0; i < files.Length; i++)
        {
            var index = i;
            var file = files[i];
            var indicator = WorkspaceStyle.ResultLabel("ok", "");
            indicator.VerticalOptions = LayoutOptions.Center;
            indicators.Add(indicator);
            var name = new Label { Text = Path.GetFileName(file.Path), FontSize = 13, MaxLines = 1, LineBreakMode = LineBreakMode.MiddleTruncation };
            var state = WorkspaceStyle.Caption(file.New ? "New" : file.Staged ? "Staged" : "Unstaged");
            var folder = Path.GetDirectoryName(file.Path);
            if (!string.IsNullOrEmpty(folder)) state.Text += $" · {folder}";
            state.MaxLines = 1;
            state.LineBreakMode = LineBreakMode.MiddleTruncation;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitionCollection(new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)), ColumnSpacing = 6 };
            row.Add(new VerticalStackLayout { Spacing = 2, Children = { name, state } });
            row.Add(indicator, 1);
            var item = new Border { Content = row, StrokeThickness = 0, Padding = new Thickness(10, 7),
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 8 }, BackgroundColor = Colors.Transparent };
            ToolTipProperties.SetText(item, file.Label);
            SemanticProperties.SetDescription(item, file.Label);
            var tap = new TapGestureRecognizer();
            tap.Tapped += async (_, _) => await SelectFile(index);
            item.GestureRecognizers.Add(tap);
            rows.Add(item);
            list.Add(item);
        }

        var left = WorkspaceStyle.Panel(fileScroll, new Thickness(4), raised: true);
        var right = WorkspaceStyle.Panel(diffScroll, new Thickness(12, 6), raised: true);
        var fileTitle = new Label { Text = $"Changed files ({files.Length})", FontSize = 13, FontAttributes = FontAttributes.Bold };
        var panes = new Grid { ColumnSpacing = 12, RowSpacing = 8 };
        panes.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(0.34, GridUnitType.Star)));
        panes.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(0.66, GridUnitType.Star)));
        panes.Add(new VerticalStackLayout { Spacing = 6, Children = { fileTitle, left } });
        var changes = new VerticalStackLayout { Spacing = 6, Children = { path, right } };
        panes.Add(changes, 1);
        void Arrange()
        {
            var compact = panes.Width > 0 && panes.Width < 610;
            if (compact != (panes.RowDefinitions.Count == 2))
            {
                panes.RowDefinitions.Clear();
                Grid.SetColumnSpan((View)panes.Children[0], compact ? 2 : 1);
                Grid.SetColumnSpan(changes, compact ? 2 : 1);
                Grid.SetColumn(changes, compact ? 0 : 1);
                Grid.SetRow(changes, compact ? 1 : 0);
                if (compact)
                {
                    panes.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                    panes.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                }
            }
            var height = Math.Clamp(Host.Height - 350, 220, 460);
            left.HeightRequest = compact ? 116 : height;
            right.HeightRequest = compact ? Math.Max(160, height - 140) : height;
        }
        panes.SizeChanged += (_, _) => Arrange();
        void Resize(object? sender, EventArgs args) => Arrange();
        panes.Loaded += (_, _) => Host.SizeChanged += Resize;
        panes.Unloaded += (_, _) => Host.SizeChanged -= Resize;
        Arrange();
        all.CheckedChanged += async (_, _) =>
        {
            for (var i = 0; i < files.Length; i++)
                UpdateIndicator(i);
            UpdateSummary();
            errorLabel.Text = "";
            await SelectFile(current);
        };
        summary.VerticalOptions = LayoutOptions.Center;
        var scope = new HorizontalStackLayout { Spacing = 6, Children = { all, allLabel, summary } };
        var pushLabel = new Label { Text = "Commit & push", FontSize = 13, VerticalOptions = LayoutOptions.Center };
        SemanticProperties.SetDescription(push, pushLabel.Text);
        pushLabel.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(() => push.IsChecked = !push.IsChecked) });
        var remote = new Picker { ItemsSource = repo?.Remotes, IsVisible = false };
        if (repo?.Remotes.Length == 1) remote.SelectedIndex = 0;
        var pushRow = new HorizontalStackLayout { Spacing = 6, Children = { push, pushLabel }, IsVisible = repo?.CanPush == true };
        push.CheckedChanged += (_, _) =>
        {
            remote.IsVisible = push.IsChecked && repo?.Tracking == false;
            UpdateSummary();
        };
        var form = WorkspaceStyle.Stack(panes, WorkspaceStyle.Field(message, "Commit message"), pushRow,
            WorkspaceStyle.Field(remote, "Publish branch to"),
            errorLabel, WorkspaceStyle.Toolbar(scope, EditorFooter(submit), embedded: true));
        submit.Clicked += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(message.Text))
            {
                WorkspaceStyle.FieldError(message, "Enter a commit message.");
                return;
            }
            var host = (MainPage)Host;
            var publish = push.IsChecked ? repo : null;
            var target = remote.SelectedItem as string;
            if (publish != null)
            {
                if (!publish.Tracking && target == null)
                {
                    WorkspaceStyle.FieldError(remote, "Select a remote.");
                    return;
                }
                if (!await ShowAlertAsync("Commit & push", $"Commit locally and push all outgoing commits to {Destination(publish, target)}?", "Commit & push", "Cancel"))
                    return;
            }
            var commitAll = all.IsChecked;
            errorLabel.Text = "";
            host.SetEditorBusy(true);
            submit.Text = "Committing…";
            try
            {
                if (publish != null) await publish.VerifyHead(default);
                await selection.Commit(message.Text.Trim(), default, commitAll);
            }
            catch (Exception error)
            {
                errorLabel.Text = error.Message;
                return;
            }
            finally
            {
                UpdateSummary();
                host.SetEditorBusy(false);
            }
            if (closed || !IsLoaded)
                return;
            closed = true;
            FinishEdit();
            host.ShowToast(commitAll ? "All changes committed." : "Selected changes committed.", "ok");
            if (publish != null)
                await Execute("Push", "", false, work: async token =>
                {
                    try { return await publish.Push(target, token); }
                    catch (InvalidOperationException error)
                    {
                        throw new InvalidOperationException($"Committed locally. Push failed.\n{error.Message}", error);
                    }
                });
            else
                await Execute("Status", "", false, notify: false);
        };
        ((MainPage)Host).OpenEditor("Commit changes", 980, () => closed = true, form);
        _ = SelectFile(0);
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
            operation = merge.Operation;
            operationTitle.Text = operation == "Conflict" ? "Unresolved conflicts" : $"{operation} in progress";
            finish.Text = operation == "Merge" ? "Finish merge" : $"Continue {operation.ToLowerInvariant()}";
            commands["Abort merge"].Text = $"Abort {operation.ToLowerInvariant()}";
            commands["Abort merge"].IsVisible = operation != "Conflict";
            var files = merge.Conflicts;
            var selected = conflicts.SelectedItem as string;
            conflicts.ItemsSource = files;
            conflicts.SelectedIndex = files.Length == 0 ? -1 : Math.Max(0, Array.IndexOf(files, selected));
            conflicts.IsVisible = openFile.IsVisible = resolve.IsVisible = files.Length > 0;
            commands["Resolve conflicts"].IsVisible = files.Length > 0;
            finish.IsVisible = files.Length == 0;
            mergeHint.Text = files.Length == 0
                ? "Conflicts resolved. Review staged changes in Status."
                : $"{files.Length} unresolved. Choose lines or edit externally.";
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
            if (command == "Track remote branch" && repo?.Local.Contains(name[(name.IndexOf('/') + 1)..]) == true)
                continue;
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
            ? $"Merge into “{destination}”."
            : $"Merge {source} into “{destination}”. Source unchanged.";
        var selected = await ((MainPage)Host).PromptFieldAsync(
            merge ? $"Merge into {destination}" : command, label, merge ? "Review merge" : "Continue",
            value => value.Length == 0 ? "Select a branch." : null, choices.Keys.ToArray(), merge ? MergeHint : null);
        return selected is null ? null : (choices[selected], selected, merge ? destination : null);
    }

    private void SelectView(string view)
    {
        selectedView = view;
        graph.IsVisible = view == "Recent commits" && graph.Children.Count > 0;
        statusTools.IsVisible = view == "Status";
        historyTools.IsVisible = view == "Recent commits";
        stashTools.IsVisible = view == "Stashes";
        branches.IsVisible = view == "Branches";
        tags.IsVisible = view == "Tags";
        WorkspaceStyle.SelectTab(tabs, tabs.First(tab => tab.Text == view));
    }

    internal override void Deactivate()
    {
        active?.Cancel();
    }

    private async Task Execute(string command, string name, bool confirm, bool notify = true,
        Func<CancellationToken, Task<string>>? work = null)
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
            if (command == "Push" && work == null)
            {
                var state = await GitRepository.Read(directory, request.Token);
                string? remote = state.Remotes.Length == 1 ? state.Remotes[0] : null;
                if (!state.Tracking && remote is null)
                {
                    remote = await Pick("Publish branch", "Remote", state.Remotes);
                    if (remote == null) return;
                }
                if (!await ShowAlertAsync("Push branch", $"Push {state.Branch} to {Destination(state, remote)}?", "Push", "Cancel")) return;
                confirm = false;
                work = token => state.Push(remote, token);
            }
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
                "Abort merge" => $"Abort this {operation.ToLowerInvariant()}? Changes made while resolving conflicts may be lost.",
                "Finish merge" => $"Continue the {operation.ToLowerInvariant()} with the staged changes?",
                "Mark resolved" => File.Exists(Path.Combine(mergeRoot, name))
                    ? $"Stage all saved changes in {name} and mark it resolved?"
                    : $"Stage the deletion of {name} and mark it resolved?",
                _ => $"Run {command}{target} in {directory}?"
            };
            if (confirm &&
                !await ShowAlertAsync(commands.GetValueOrDefault(command)?.Text ?? command, message, destination is null ? "Continue" : "Merge", "Cancel"))
                return;
            request.Token.ThrowIfCancellationRequested();
            if (destination is not null &&
                await GitStatus.RunAsync(directory, "Current branch", "", request.Token) != destination)
                throw new InvalidOperationException("The current branch changed. Reopen Merge branch to review the destination.");
            if (tabs.Any(tab => tab.Text == command))
                SelectView(command);
            var title = commands.GetValueOrDefault(command)?.Text ?? command;
            heading.Text = title + "…";
            progress.IsVisible = true;
            cancel.IsVisible = true;
            output.Text = "";
            if (command == "Recent commits") work = DrawHistory;
            var result = work != null ? await work(request.Token) : await GitStatus.RunAsync(directory, command, name, request.Token);
            if (command == "Fetch")
            {
                var fetched = await GitRepository.Read(directory, request.Token);
                result = (result + "\n" + await fetched.Incoming(request.Token)).Trim();
            }
            if (selectedView == "Recent commits" && command != selectedView)
                await DrawHistory(request.Token);
            if (selectedView == "Stashes" && command is "Stash changes" or "Apply stash" or "Drop stash")
            {
                var list = await GitStatus.RunAsync(directory, "Stashes", "", request.Token);
                result = result + "\n" + (list.Length == 0 ? "No stashes." : list);
            }
            if (command == "Stashes" && result.Length == 0)
                result = "No stashes.";
            WorkspaceStyle.SetOutput(output, result.Length == 0 && command != "Recent commits" ? "Completed." : result);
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
                    await RefreshRepository();
                heading.Text = commands.GetValueOrDefault(command)?.Text ?? command;
                progress.IsVisible = !tabs.Any(tab => tab.Text == command);
            }
            active = null;
            conflicts.IsEnabled = true;
            foreach (var button in actions)
                button.IsEnabled = true;
            UpdateActions();
            if (IsLoaded && Host is MainPage page)
                page.RefreshGitAlerts(force: true);
        }
    }
}
