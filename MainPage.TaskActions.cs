using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ProdKeeper.Core;
using static ProdKeeper.WorkspaceStyle;

namespace ProdKeeper;

public partial class MainPage
{
    private static readonly (string Key, string Label)[] TaskFilters =
        [("open", "Open"), ("backlog", "Backlog"), ("done", "Done"), ("all", "All")];
    private static readonly int[] TaskEstimates = [0, 1, 2, 3, 5, 8, 13];
    private string taskFilter = "open";

    private readonly Microsoft.UI.Xaml.Input.PointerEventHandler mouseNavigation;

    private void OnMouseNavigation(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs args)
    {
        if (!profile.IsUnlocked || DialogOverlay.IsVisible)
            return;
        var change = args.GetCurrentPoint(null).Properties.PointerUpdateKind;
        var direction = change switch
        {
            Microsoft.UI.Input.PointerUpdateKind.XButton1Pressed => -1,
            Microsoft.UI.Input.PointerUpdateKind.XButton2Pressed => 1,
            _ => 0
        };
        if (direction == 0)
            return;
        args.Handled = true;
        NavigateHistory(direction);
    }

    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        if (args.OldHandler?.PlatformView is Microsoft.UI.Xaml.UIElement root)
            root.RemoveHandler(Microsoft.UI.Xaml.UIElement.PointerPressedEvent, mouseNavigation);
        base.OnHandlerChanging(args);
    }

    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
        SyncNativeTheme();
        if (Handler?.PlatformView is not Microsoft.UI.Xaml.UIElement root)
            return;
        root.AddHandler(Microsoft.UI.Xaml.UIElement.PointerPressedEvent, mouseNavigation, true);
        root.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        var escape = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = Windows.System.VirtualKey.Escape };
        escape.Invoked += (_, args) =>
        {
            if (!DialogOverlay.IsVisible || !DialogContent.IsEnabled)
                return;
            args.Handled = true;
            CloseDialog();
        };
        root.KeyboardAccelerators.Add(escape);
    }

    private IEnumerable<Button> TaskFilterButtons() => TaskFilters.Select(item =>
        ActionButton(item.Label, () => { if (taskFilter != item.Key) { taskFilter = item.Key; RenderTasks(); } }, taskFilter == item.Key ? "SelectedTab" : "NavButton"))
        .ToArray();

    private IEnumerable<JsonObject> FilterTasks(IEnumerable<JsonObject> tasks) => tasks
        .Where(task => taskFilter switch
        {
            "all" => true,
            "open" => Field(task, "status") is "todo" or "doing",
            _ => Field(task, "status") == taskFilter
        })
        .OrderBy(task => Field(task, "status") == "done")
        .ThenByDescending(ProjectPriority);

    private Action? cancelEditor;

    internal void OpenEditor(string title, Action? cancel, params View[] fields)
    {
        cancelEditor = cancel;
        ShowDialog(title, fields);
    }

    internal void FinishEditor()
    {
        cancelEditor = null;
        CloseDialog();
    }

    private void ShowDialog(string title, params View[] controls) => ShowSizedDialog(title, 660, controls);

    private void ShowSizedDialog(string title, double maxWidth, params View[] controls)
    {
        DialogCard.MaximumWidthRequest = maxWidth;
        PositionDialog(Width, Height);
        var heading = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)] };
        heading.Add(new Label { Text = title, FontSize = 18, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center });
        var close = ActionButton("×", CloseDialog, "NavButton");
        SemanticProperties.SetDescription(close, "Close dialog");
        heading.Add(close, 1);
        DialogContent.Content = Stack([heading, Divider(), ..controls]);
        WorkspaceShell.IsEnabled = TopBar.IsEnabled = false;
        DialogOverlay.IsVisible = true;
        _ = DialogContent.ScrollToAsync(0, 0, false);
        Reveal(DialogCard);
    }

    private void CloseDialog()
    {
        DialogOverlay.IsVisible = false;
        var old = DialogContent.Content as Layout;
        DialogContent.Content = null;
        old?.Children.Clear();
        var cancel = cancelEditor;
        cancelEditor = null;
        if (profile.IsUnlocked) cancel?.Invoke();
        VaultSecret.Text = "";
        WorkspaceShell.IsEnabled = TopBar.IsEnabled = true;
    }

    private void OnDialogDismiss(object? sender, TappedEventArgs e)
    {
        if (DialogContent.IsEnabled)
            CloseDialog();
    }

    private void PositionDialog(double width, double height)
    {
        DialogCard.WidthRequest = Math.Clamp(width - 40, 0, DialogCard.MaximumWidthRequest);
        DialogCard.MaximumHeightRequest = Math.Max(0, height - 40);
    }

    private void OpenTaskDialog(string? projectId = null, string? taskId = null)
    {
        var document = profile.ReadProjects();
        var owners = Choices(document, "projects", "name");
        var owner = owners.Find(item => item.Id == projectId) ?? owners.FirstOrDefault();
        if (owner is null)
        {
            Status.Text = "Create a project first.";
            return;
        }
        var source = Find(document, "projects", owner)!;
        var task = Records(source, "tasks").FirstOrDefault(item => Field(item, "id") == taskId);
        if (taskId is not null && task is null)
            return;

        var title = new Entry { Text = task is null ? "" : Field(task, "title"), Placeholder = "What needs to be done?" };
        var project = new Picker { Title = "Project", ItemsSource = owners, SelectedItem = owner };
        var status = new Picker
        {
            Title = "Status", ItemsSource = TaskColumns,
            SelectedIndex = task is null ? 0 : Math.Max(0, Array.IndexOf(TaskStates, Field(task, "status")))
        };
        var priority = new Picker
        {
            Title = "Priority", ItemsSource = new[] { "Low", "Normal", "High" },
            SelectedIndex = task is null ? 1 : ProjectPriority(task)
        };
        var estimate = new Picker { Title = "Estimate (story points)", ItemsSource = TaskEstimates.Select(value => value == 0 ? "None" : value.ToString()).ToArray(),
            SelectedIndex = Math.Max(0, Array.IndexOf(TaskEstimates, (int?)task?["estimate"] ?? 0)) };
        var blocked = new CheckBox { IsChecked = (bool?)task?["blocked"] == true, IsEnabled = status.SelectedIndex == 2, WidthRequest = 26 };
        SemanticProperties.SetDescription(blocked, "Blocked");
        status.SelectedIndexChanged += (_, _) => blocked.IsEnabled = status.SelectedIndex == 2;
        var branch = new Picker { Title = "Git branch" };
        var extra = new List<View>();
        var message = Caption("");
        var save = new Button { Text = "Save", Style = Get("PrimaryButton") };
        var buttons = new List<View> { ActionButton("Cancel", CloseDialog), save };
        if (task is not null)
        {
            buttons.Insert(0, ActionButton("Delete", async () =>
            {
                if (!await DisplayAlertAsync("Delete task", "Delete this task?", "Delete", "Cancel") || !profile.IsUnlocked)
                    return;
                try
                {
                    var data = profile.ReadProjects();
                    var currentProject = Find(data, "projects", owner);
                    var tasks = currentProject?["tasks"] as JsonArray;
                    var current = tasks?.OfType<JsonObject>().FirstOrDefault(item => Field(item, "id") == taskId);
                    if (current is null)
                        return;
                    if ((long?)current["doneAt"] > 0)
                    {
                        var archive = (JsonArray)(data["archive"] ??= new JsonArray());
                        archive.Add(new JsonObject { ["pid"] = owner.Id, ["app"] = owner.Label, ["t"] = current.DeepClone() });
                        while (archive.Count > 5000)
                            archive.RemoveAt(0);
                    }
                    tasks!.Remove(current);
                    profile.SaveProjects(data);
                    CloseDialog();
                    if (TaskPanel.IsVisible)
                        RenderTasks();
                }
                catch (Exception error) { message.Text = error.Message; }
            }, "DangerButton"));
            if (Field(source, "repoPath").Length != 0 && Field(task, "status") != "done")
                extra.Add(Actions(ActionButton("Start branch", async () =>
                {
                    var original = Field(task, "branch");
                    var slug = Regex.Replace(Field(task, "title").ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
                    var name = original.Length > 0 ? original : $"task-{Field(task, "num")}" +
                        (slug.Length == 0 ? "" : "-" + slug[..Math.Min(slug.Length, 40)]);
                    try
                    {
                        if (!await DisplayAlertAsync("Start branch", $"Switch to {name} and move this task to In progress?", "Start", "Cancel") ||
                            !await AllowWorkInProgress(task, "doing"))
                            return;
                        DialogContent.IsEnabled = false;
                        await GitStatus.RunAsync(Field(source, "repoPath"), original.Length == 0 ? "Create branch" : "Switch branch", name, default);
                        if (!profile.IsUnlocked)
                            return;
                        SaveTask(owner.Id, taskId, owner.Id, Field(task, "title"), "doing", ProjectPriority(task),
                            (int?)task["estimate"] ?? 0, (bool?)task["blocked"] == true, name);
                        CloseDialog();
                        RenderTasks();
                    }
                    catch (Exception error) { message.Text = error.Message; }
                    finally { DialogContent.IsEnabled = true; }
                })));
        }

        async Task PopulateBranches()
        {
            if (project.SelectedItem is not Choice target)
                return;
            var linked = target.Id == owner.Id && task is not null ? Field(task, "branch") : "";
            var choices = new List<Choice> { new("", "No branch") };
            if (linked.Length > 0)
                choices.Add(new Choice(linked, linked));
            branch.ItemsSource = choices.ToArray();
            branch.SelectedIndex = linked.Length > 0 ? 1 : 0;
            var repository = Find(document, "projects", target);
            if (repository is null || Field(repository, "repoPath").Length == 0)
                return;
            try
            {
                var output = await GitStatus.RunAsync(Field(repository, "repoPath"), "Local branches", "", default);
                if (!Equals(project.SelectedItem, target) || !DialogOverlay.IsVisible)
                    return;
                choices.AddRange(output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(name => name != linked).Select(name => new Choice(name, name)));
                var selection = (branch.SelectedItem as Choice)?.Id;
                branch.ItemsSource = choices;
                branch.SelectedItem = choices.Find(item => item.Id == selection) ?? choices[0];
            }
            catch (Exception) { }
        }

        project.SelectedIndexChanged += async (_, _) => await PopulateBranches();
        save.Clicked += async (_, _) =>
        {
            var text = title.Text?.Trim() ?? "";
            if (text.Length == 0 || project.SelectedItem is not Choice target || status.SelectedIndex < 0)
            {
                message.Text = "Enter a task title and choose a project and status.";
                return;
            }
            var state = TaskStates[status.SelectedIndex];
            save.IsEnabled = false;
            try
            {
                if (!await AllowWorkInProgress(task, state))
                    return;
                SaveTask(owner.Id, taskId, target.Id, text, state, priority.SelectedIndex,
                    TaskEstimates[Math.Max(0, estimate.SelectedIndex)], blocked.IsChecked, (branch.SelectedItem as Choice)?.Id ?? "");
                CloseDialog();
                RenderTasks();
            }
            catch (Exception error) { message.Text = error.Message; }
            finally { save.IsEnabled = true; }
        };
        var heading = task is null ? "New task" : $"T-{Field(task, "num")} · Edit task";
        ShowDialog(heading, [title, DialogPair(project, status), DialogPair(priority, estimate),
            Actions(blocked, Caption("Blocked · waiting on CI, a review or someone else")), branch, ..extra,
            message, Actions(buttons.ToArray())]);
        title.Focus();
        _ = PopulateBranches();
    }

    private static Grid DialogPair(View left, View right)
    {
        var grid = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)], ColumnSpacing = 12 };
        grid.Add(left);
        grid.Add(right, 1);
        return grid;
    }

    private void SaveTask(string fromId, string? taskId, string projectId, string title, string state, int priority,
        int estimate, bool blocked, string branch)
    {
        var data = profile.ReadProjects();
        var projects = Records(data, "projects").ToArray();
        var target = projects.First(project => Field(project, "id") == projectId);
        var source = projects.FirstOrDefault(project => Field(project, "id") == fromId);
        var task = source is null ? null : Records(source, "tasks").FirstOrDefault(item => Field(item, "id") == taskId);
        if (taskId is not null && task is null)
            throw new InvalidOperationException("The task no longer exists.");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        task ??= new JsonObject { ["id"] = Guid.NewGuid().ToString(), ["createdAt"] = now };
        if (task.Parent is null || fromId != projectId)
        {
            var tasks = (JsonArray)(target["tasks"] ??= new JsonArray());
            var number = Math.Max((int?)target["taskSeq"] ?? 0, tasks.OfType<JsonObject>().Select(item => (int?)item["num"] ?? 0).DefaultIfEmpty().Max()) + 1;
            target["taskSeq"] = number;
            task["num"] = number;
            if (task.Parent is JsonArray previous)
                previous.Remove(task);
            task["sprintId"] = "";
            tasks.Add(task);
        }
        task["title"] = title;
        task["priority"] = priority;
        task["estimate"] = estimate;
        task["blocked"] = blocked && state == "doing";
        if (Field(task, "branch") != branch)
            task["branchAt"] = branch.Length == 0 ? 0 : now;
        task["branch"] = branch;
        ChangeTaskStatus(target, task, state, now);
        profile.SaveProjects(data);
    }

    private Task<bool> AllowWorkInProgress(JsonObject? task, string state)
    {
        if (state != "doing" || (string?)task?["status"] == "doing")
            return Task.FromResult(true);
        var data = profile.ReadProjects();
        var limit = (int?)data["settings"]?["wip"] ?? 3;
        var current = Records(data, "projects").SelectMany(project => Records(project, "tasks"))
            .Count(item => Field(item, "status") == "doing" && (bool?)item["blocked"] != true);
        return limit <= 0 || current < limit ? Task.FromResult(true) :
            DisplayAlertAsync("Work in progress limit", $"You already have {current} tasks in progress across all projects (limit {limit}).",
                "Move anyway", "Cancel");
    }

    private void QuickAddTask(string projectId)
    {
        var quick = new Entry { Placeholder = "Add to backlog…" };
        var feedback = Caption("");
        void Add()
        {
            var text = quick.Text?.Trim() ?? "";
            if (text.Length == 0)
                return;
            try
            {
                SaveTask(projectId, null, projectId, text, "backlog", 1, 0, false, "");
                RenderTasks();
                quick.Text = "";
                feedback.Text = "Added to backlog.";
                quick.Focus();
            }
            catch (Exception error) { feedback.Text = error.Message; }
        }
        quick.Completed += (_, _) => Add();
        ShowDialog("Quick add to backlog", quick, feedback,
            Actions(ActionButton("Add", Add, "PrimaryButton"), ActionButton("Done", CloseDialog)));
        quick.Dispatcher.Dispatch(() => quick.Focus());
    }
}
