using ProdKeeper.Core;
using static ProdKeeper.WorkspaceStyle;

namespace ProdKeeper;

public sealed partial class GitPage
{
    private readonly Dictionary<string, Button> commands = [];
    private readonly Label repoTitle = new() { Text = "Repository", FontAttributes = FontAttributes.Bold };
    private readonly Label tracking = Caption("", 13);
    private readonly HorizontalStackLayout syncActions = new() { Spacing = 8, IsVisible = false };
    private readonly Label changed = ResultLabel("neutral", "");
    private readonly Label operationTitle = new() { FontAttributes = FontAttributes.Bold };
    private readonly View statusTools, historyTools, stashTools;
    private Window? observedWindow;
    private GitRepository? repo;
    private string selectedView = "Status";
    private string operation = "Merge";
    private bool preparing;
    private MainPage Page => (MainPage)Host;

    private static string Destination(GitRepository state, string? remote) =>
        state.Tracking ? state.Upstream : $"{remote}/{state.Branch} and set it as the upstream";

    private async void OnActivated(object? sender, EventArgs e)
    {
        if (!IsLoaded || active != null || preparing || Page.EditorVisible)
            return;
        await Execute(selectedView, "", false, notify: false);
    }

    private View TrackingRow()
    {
        tracking.VerticalOptions = LayoutOptions.Center;
        foreach (var button in new[] { Tool("Incoming", Incoming), Tool("Outgoing", Outgoing) })
        {
            button.FontSize = 13;
            button.Padding = new Thickness(10, 4);
            button.MinimumHeightRequest = button.HeightRequest = 32;
            syncActions.Add(button);
        }
        var row = new Grid
        {
            ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)],
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)],
            ColumnSpacing = 12
        };
        row.Add(tracking);
        row.Add(syncActions, 1);
        row.SizeChanged += (_, _) =>
        {
            var compact = row.Width < 460;
            Grid.SetColumnSpan(tracking, compact ? 2 : 1);
            Grid.SetColumn(syncActions, compact ? 0 : 1);
            Grid.SetColumnSpan(syncActions, compact ? 2 : 1);
            Grid.SetRow(syncActions, compact ? 1 : 0);
            row.RowSpacing = compact && syncActions.IsVisible ? 8 : 0;
        };
        return row;
    }

    private async Task RefreshRepository()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            repo = await GitRepository.Read(directory, timeout.Token);
            var branch = repo.Attached ? repo.Branch : $"Detached HEAD · {repo.Head[..8]}";
            repoTitle.Text = $"{Path.GetFileName(Path.TrimEndingDirectorySeparator(directory))}  /  {branch}";
            ToolTipProperties.SetText(repoTitle, repoTitle.Text);
            tracking.Text = repo.Tracking ? $"Upstream  ·  {repo.Upstream}"
                : repo.Attached ? "No upstream branch" : "Switch to a branch to publish changes.";
            ToolTipProperties.SetText(tracking, tracking.Text);
            commands["Incoming"].Text = $"↓ Incoming  {repo.Behind}";
            commands["Outgoing"].Text = $"↑ Outgoing  {repo.Ahead}";
            syncActions.IsVisible = repo.Tracking;
            changed.Text = repo.Changes switch { 0 => "Working tree clean", 1 => "1 changed file", _ => $"{repo.Changes} changed files" };
            ApplyStatusColor(changed, Label.TextColorProperty, repo.Conflicted ? "fail" : repo.Changes > 0 ? "warn" : "ok");
            await RefreshMergeAsync();
        }
        catch (Exception error)
        {
            repo = null;
            repoTitle.Text = "Repository unavailable";
            syncActions.IsVisible = false;
            changed.Text = tracking.Text = "";
            mergePanel.IsVisible = false;
            SetOutput(output, error.Message, true);
        }
    }

    private void UpdateActions()
    {
        var state = repo;
        foreach (var (key, button) in commands)
        {
            button.IsEnabled = state != null && (key switch
            {
                "Fetch" => state.Remotes.Length > 0,
                "Incoming" => state.Behind > 0,
                "Outgoing" => state.Ahead > 0,
                "View commit" => state.HasHead || state.Remote.Length > 0,
                "Compare branches" => state.Local.Length + state.Remote.Length > 1,
                "View stash" => state.HasStashes,
                "Resolve conflicts" or "Mark resolved" => conflicts.SelectedIndex >= 0,
                "Finish merge" or "Abort merge" => mergePanel.IsVisible,
                _ when mergePanel.IsVisible || state.Conflicted => false,
                "Push" => state.CanPush && state.HasHead && (!state.Tracking || state.Ahead > 0 && state.Behind == 0),
                "Pull" => state.Tracking && state.Behind > 0 && state.Ahead == 0,
                "Commit" or "Discard changes" => state.Changes > 0,
                "Save stash" or "Stash changes" => state.Changes > 0 && state.HasHead,
                "Apply stash" or "Drop stash" => state.HasStashes,
                "Undo last commit" => state.CanUndo,
                "Switch branch" or "Delete merged branch" => state.Local.Any(b => b != state.Branch),
                "Rename branch" => state.Local.Length > 0,
                "Track remote branch" => state.Remote.Any(b => !state.Local.Contains(b[(b.IndexOf('/') + 1)..])),
                "Merge branch" => state.Attached && state.Local.Length + state.Remote.Length > 1,
                "Cherry-pick" or "Revert" => state.HasHead && state.Changes == 0,
                "Push tag" => state.Remotes.Length > 0,
                _ => state.HasHead
            });
        }
    }

    private Button Tool(string text, Func<Task> start, bool danger = false)
    {
        var button = new Button { Text = text };
        if (danger) button.Style = Get("DangerButton");
        button.Clicked += async (_, _) =>
        {
            if (preparing || active != null || repo == null) return;
            preparing = true;
            try { await start(); }
            catch (Exception e)
            {
                if (IsLoaded) SetOutput(output, e.Message, true);
            }
            finally { preparing = false; }
        };
        commands[text] = button;
        actions.Add(button);
        return button;
    }

    private Task<string?> Pick(string title, string label, string[] choices)
    {
        if (choices.Length == 0) throw new InvalidOperationException("No options available.");
        return Page.PromptFieldAsync(title, label, "Continue",
            value => value.Length == 0 ? "Select an option." : null, choices);
    }

    private Task Job(string title, params string[] args) =>
        Execute(title, "", false, work: token => GitStatus.InvokeAsync(directory, args, token, raw: false));

    private Task Incoming() => Execute("Incoming", "", false, false, repo!.Incoming);
    private Task Outgoing() => Job("Outgoing", "log", "--stat", "--oneline", "-100", "@{upstream}..HEAD");

    private async Task Undo()
    {
        var state = repo!;
        if (await ShowAlertAsync("Undo last commit",
            $"Move {state.Branch} back one commit from {state.Head[..8]}? Files and staged changes are kept. Remote checks use the last fetch.", "Undo", "Cancel"))
            await Execute("Undo last commit", "", false, work: state.Undo);
    }

    private async Task Stash()
    {
        var name = await PromptAsync("Stash changes", "Stash message (includes untracked files)", "Stash",
            text => string.IsNullOrWhiteSpace(text) ? "Enter a stash message." : null);
        if (name != null) await Job("Stash changes", "stash", "push", "--include-untracked", "-m", name);
    }

    private async Task StashAction(string action)
    {
        var data = await GitStatus.InvokeAsync(directory, ["stash", "list", "--format=%H%x09%gd  %s"], default);
        var rows = data.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(r => r.TrimEnd('\r').Split('\t', 2))
            .ToDictionary(parts => parts[1], parts => parts[0]);
        var selected = await Pick(action, "Saved changes", rows.Keys.ToArray());
        if (selected == null) return;
        var id = rows[selected];
        if (action == "View stash")
        {
            await Job(action, "stash", "show", "--include-untracked", "-p", "--no-color", id);
            return;
        }
        var drop = action == "Drop stash";
        if (!await ShowAlertAsync(action, drop ? $"Permanently remove {selected}?" :
            $"Apply {selected} to {repo!.Branch}? The stash will be kept.", drop ? "Drop" : "Apply", "Cancel")) return;
        if (!drop) await Job(action, "stash", "apply", id);
        else
        {
            var reference = selected.Split(' ')[0];
            if ((await GitStatus.InvokeAsync(directory, ["rev-parse", "--verify", reference], default)).Trim() != id)
                throw new InvalidOperationException("Stash list changed. Select again.");
            await Job(action, "stash", "drop", reference);
        }
    }

    private Task Rename()
    {
        var branches = new Picker { ItemsSource = repo!.Local, SelectedItem = repo.Branch };
        var name = new Entry();
        var submit = new Button { Text = "Rename" };
        submit.Clicked += async (_, _) =>
        {
            if (branches.SelectedItem is not string source) { FieldError(branches, "Select a branch."); return; }
            var target = name.Text?.Trim() ?? "";
            if (GitStatus.ReferenceError(target) is { } error) { FieldError(name, error); return; }
            if (repo.Local.Contains(target)) { FieldError(name, "This local branch already exists."); return; }
            FinishEdit();
            await Job("Rename branch", "branch", "-m", "--", source, target);
        };
        Edit("Rename local branch", Stack(Field(branches, "Local branch"), Field(name, "New branch name"),
            Caption("Remote branch names stay unchanged."), EditorFooter(submit)));
        return Task.CompletedTask;
    }

    private Task Compare()
    {
        var refs = repo!.Local.Select(b => ($"{b} (local)", "refs/heads/" + b))
            .Concat(repo.Remote.Select(b => ($"{b} (remote)", "refs/remotes/" + b))).ToDictionary(r => r.Item1, r => r.Item2);
        var names = refs.Keys.ToArray();
        var from = new Picker { ItemsSource = names, SelectedItem = $"{repo.Branch} (local)" };
        var to = new Picker { ItemsSource = names };
        var submit = new Button { Text = "Compare" };
        submit.Clicked += async (_, _) =>
        {
            if (from.SelectedItem is not string a) { FieldError(from, "Select the base branch."); return; }
            if (to.SelectedItem is not string b || b == a) { FieldError(to, "Select a different branch."); return; }
            FinishEdit();
            await Execute("Compare branches", "", false, false, async token =>
            {
                var log = await GitStatus.InvokeAsync(directory, ["log", "--oneline", "-100", refs[a] + ".." + refs[b], "--"], token);
                var diff = await GitStatus.InvokeAsync(directory, ["diff", "--no-color", "--stat", "--patch", refs[a] + "..." + refs[b], "--"], token);
                return $"{b} → {a}\n{log}\n{(diff.Length == 0 ? "No incoming changes." : diff)}";
            });
        };
        Edit("Compare branches", Stack(Field(from, "Base branch"), Field(to, "Incoming branch"),
            Caption("Incoming changes since the common ancestor. Read-only."), EditorFooter(submit)));
        return Task.CompletedTask;
    }

    private Task History() => HistoryAction("View commit");

    private async Task HistoryAction(string action)
    {
        var rows = (await GitStatus.InvokeAsync(directory, ["log", "--all", "-200", "--format=%H%x09%P%x09%h  %cs  %s"], default))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r').Split('\t', 3))
            .Where(r => action == "View commit" || !r[1].Contains(' ') && (action != "Cherry-pick" || r[0] != repo!.Head))
            .ToDictionary(r => r[2], r => r[0]);
        var choice = await Pick(action, "Commit", rows.Keys.ToArray());
        if (choice == null) return;
        var id = rows[choice];
        if (action == "View commit")
        {
            await ShowCommitDetails(id);
            return;
        }
        if (!await ShowAlertAsync(action, $"{action} “{choice}” on {repo!.Branch}? This creates a local commit.", action, "Cancel")) return;
        await repo.VerifyHead(default);
        await Job(action, action.ToLowerInvariant(), "--no-edit", id);
    }
}
