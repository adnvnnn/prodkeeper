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
            if (pendingView != null)
            {
                CancelPendingView();
                args.Handled = true;
                return;
            }
            if (!DialogOverlay.IsVisible || !DialogContent.IsEnabled)
                return;
            args.Handled = true;
            DismissDialog();
        };
        root.KeyboardAccelerators.Add(escape);
    }

    private IEnumerable<Button> TaskFilterButtons() => TaskFilters.Select(item =>
        ActionButton(item.Label, () => SwitchTasks(filter: item.Key), taskFilter == item.Key ? "SelectedTab" : "NavButton"))
        .ToArray();

    private void SwitchTasks(string? filter = null, bool? list = null)
    {
        CancelPendingView();
        if (filter == taskFilter || list == taskList)
            return;
        LoadTab("Tasks", data =>
        {
            if (list.HasValue)
            {
                taskList = list.Value;
                ShowProjectTab("tasks", data: data);
            }
            else
            {
                taskFilter = filter!;
                RenderTasks(data);
            }
        });
    }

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
    private Action<bool>? finishConfirmation;

    internal Task<bool> ShowAlertAsync(string title, string message, string accept, string? cancel = null)
    {
        if (finishConfirmation != null || !DialogContent.IsEnabled || !profile.IsUnlocked)
            return Task.FromResult(false);

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var restoreEditor = DialogOverlay.IsVisible;
        var previousTitle = DialogTitle.Text;
        var previousWidth = DialogCard.MaximumWidthRequest;
        finishConfirmation = accepted =>
        {
            finishConfirmation = null;
            ConfirmationContent.IsVisible = false;
            ConfirmationMessage.Text = "";
            DialogOverlay.IsVisible = restoreEditor;
            DialogContent.IsVisible = true;
            DialogTitle.Text = previousTitle;
            DialogCard.MaximumWidthRequest = previousWidth;
            PositionDialog(Width, Height);
            if (restoreEditor) DialogClose.Focus();
            completion.TrySetResult(accepted);
        };

        // Keep the editor mounted so cancellation preserves unsaved fields.
        DialogContent.IsVisible = false;
        DialogTitle.Text = title;
        DialogCard.MaximumWidthRequest = 480;
        PositionDialog(Width, Height);
        ConfirmationMessage.Text = message;
        ConfirmationCancel.Text = cancel;
        ConfirmationCancel.IsVisible = cancel != null;
        ConfirmationAccept.Text = accept;
        ConfirmationContent.IsVisible = true;
        DialogOverlay.IsVisible = true;
        (cancel is null ? ConfirmationAccept : ConfirmationCancel).Focus();
        _ = ConfirmationContent.ScrollToAsync(0, 0, false);
        return completion.Task;
    }

    private void DismissDialog()
    {
        if (finishConfirmation is { } finish) finish(false);
        else CloseDialog();
    }

    private TaskCompletionSource<string?>? pendingPrompt;

    internal Task<string?> PromptFieldAsync(string title, string label, string accept,
        Func<string, string?>? validate, string[]? choices = null, Func<string?, string>? selectionHint = null)
    {
        // A background approval must never replace an open editor or approve on dismissal.
        if (!profile.IsUnlocked || DialogOverlay.IsVisible)
            return Task.FromResult<string?>(null);

        var completion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        View input = choices is null ? new Entry() : new Picker { ItemsSource = choices };
        SemanticProperties.SetDescription(input, label);
        void Submit()
        {
            if (pendingPrompt != completion)
                return;
            var value = input is Picker picker ? picker.SelectedItem as string : ((Entry)input).Text;
            value ??= "";
            if (validate?.Invoke(value) is { } error)
            {
                FieldError(input, error);
                return;
            }
            pendingPrompt = null;
            CloseDialog();
            completion.TrySetResult(value);
        }
        if (input is Entry entry)
            entry.Completed += (_, _) => Submit();
        var footer = EditorFooter(ActionButton(accept, Submit));
        var field = WorkspaceStyle.Field(input, label);
        if (input is Picker list && selectionHint is not null)
        {
            var hint = WorkspaceStyle.Caption(selectionHint(null), 13);
            list.SelectedIndexChanged += (_, _) => hint.Text = selectionHint(list.SelectedItem as string);
            ShowDialog(title, 480, field, hint, footer);
        }
        else
            ShowDialog(title, 480, field, footer);
        pendingPrompt = completion;
        if (input is Entry textField)
            FocusDialogField(textField);
        return completion.Task;
    }

    internal View EditorFooter(Button submit)
    {
        submit.Style = Get("DialogPrimary");
        return new HorizontalStackLayout
        {
            HorizontalOptions = LayoutOptions.End, Margin = new Thickness(0, 8, 0, 0), Spacing = 8,
            Children = { ActionButton("Cancel", DismissDialog, "NavButton"), submit }
        };
    }

    internal void OpenEditor(string title, Action? cancel, params View[] fields)
    {
        cancelEditor = cancel;
        ShowDialog(title, fields);
    }

    internal void OpenEditor(string title, double width, Action? cancel, params View[] fields)
    {
        cancelEditor = cancel;
        ShowDialog(title, width, fields);
    }

    internal void FinishEditor()
    {
        cancelEditor = null;
        CloseDialog();
    }

    internal void SetEditorBusy(bool busy) => DialogContent.IsEnabled = !busy;
    internal bool EditorVisible => DialogOverlay.IsVisible;

    internal static void FocusDialogField(InputView field)
    {
        if (field.IsLoaded)
            field.Focus();
        else
            field.Loaded += OnLoaded;

        void OnLoaded(object? sender, EventArgs args)
        {
            field.Loaded -= OnLoaded;
            field.Focus();
        }
    }

    internal void ShowDialog(string title, params View[] controls)
    {
        var width = controls.Contains(ProjectEditor) || controls.Contains(VaultEditor) ? 480
            : controls.FirstOrDefault() is VerticalStackLayout { Children: [Label, Entry] } ? 520 : 660;
        ShowDialog(title, width, controls);
    }

    internal void ShowDialog(string title, double maxWidth, params View[] controls)
    {
        finishConfirmation?.Invoke(false);
        if (pendingPrompt is not null)
            CloseDialog();
        CancelPendingView();
        DialogCard.MaximumWidthRequest = maxWidth;
        PositionDialog(Width, Height);
        DialogTitle.Text = title;
        DialogBody.Children.Clear();
        foreach (var control in controls)
            DialogBody.Children.Add(control);
        DialogOverlay.IsVisible = true;
        DialogClose.Focus();
        _ = DialogContent.ScrollToAsync(0, 0, false);
    }

    // The overlay intercepts pointer input. Guard keyboard focus without disabling every
    // control in the underlying workspace, which triggers a full visual-state update.
    private void GuardBackgroundFocus(object? sender, Microsoft.UI.Xaml.Input.GettingFocusEventArgs args)
    {
        if (DialogOverlay.IsVisible)
            args.TryCancel();
    }

    private void ConfigureDialogFocus()
    {
        foreach (var area in new[] { TopBar, WorkspaceShell })
        {
            area.HandlerChanging += (_, args) =>
            {
                if (args.OldHandler?.PlatformView is Microsoft.UI.Xaml.UIElement old)
                    old.GettingFocus -= GuardBackgroundFocus;
            };
            area.HandlerChanged += (_, _) =>
            {
                if (area.Handler?.PlatformView is Microsoft.UI.Xaml.UIElement root)
                    root.GettingFocus += GuardBackgroundFocus;
            };
        }
        DialogOverlay.HandlerChanged += (_, _) =>
        {
            if (DialogOverlay.Handler?.PlatformView is Microsoft.UI.Xaml.UIElement root)
                root.TabFocusNavigation = Microsoft.UI.Xaml.Input.KeyboardNavigationMode.Cycle;
        };
    }

    internal void CloseDialog()
    {
        finishConfirmation?.Invoke(false);
        CancelPendingView();
        DialogOverlay.IsVisible = false;
        DialogBody.Children.Clear();
        DialogTitle.Text = "";
        pendingPrompt?.TrySetResult(null);
        pendingPrompt = null;
        var cancel = cancelEditor;
        cancelEditor = null;
        if (profile.IsUnlocked) cancel?.Invoke();
        VaultSecret.Text = "";
        ClearTemplateFields();
    }

    private void OnDialogDismiss(object? sender, TappedEventArgs e)
    {
        if (DialogContent.IsEnabled)
            DismissDialog();
    }

    private void PositionDialog(double width, double height)
    {
        DialogCard.WidthRequest = Math.Clamp(width - 40, 0, DialogCard.MaximumWidthRequest);
        DialogCard.MaximumHeightRequest = Math.Max(0, height - 40);
    }

    private void OnNewTask(object? sender, EventArgs e) =>
        OpenTaskDialog(section == "Project" ? (Projects.SelectedItem as Choice)?.Id : null);

    private void OpenTaskDialog(string? projectId = null, string? taskId = null) =>
        LoadView("Task editor", document => BuildTaskDialog(document, projectId, taskId));

    private void BuildTaskDialog(JsonObject document, string? projectId, string? taskId)
    {
        var owners = Choices(document, "projects", "name");
        var owner = owners.Find(item => item.Id == projectId) ?? owners.FirstOrDefault();
        if (owner is null)
            return;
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
        var extra = new List<View>();
        var message = new Label { Text = "", Style = Get("DialogMessage") };
        var save = new Button { Text = "Save", Style = Get("DialogPrimary") };
        var footer = new Grid
        {
            ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto)],
            ColumnSpacing = 8, Margin = new Thickness(0, 8, 0, 0)
        };
        footer.Add(ActionButton("Cancel", CloseDialog, "NavButton"), 1);
        footer.Add(save, 2);
        if (task is not null)
        {
            footer.Add(ActionButton("Delete", async () =>
            {
                if (!await ShowAlertAsync("Delete task", "Delete this task?", "Delete", "Cancel") || !profile.IsUnlocked)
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
                    ShowToast("Task deleted.");
                    CloseDialog();
                    if (TaskPanel.IsVisible)
                        RenderTasks();
                }
                catch (Exception error)
                {
                    message.Text = error.Message;
                    ShowToast("Could not delete task.", "fail");
                }
            }, "DialogDelete"));
            if (Field(source, "repoPath").Length != 0 && Field(task, "status") != "done")
                extra.Add(Actions(ActionButton("Start branch", async () =>
                {
                    var original = Field(task, "branch");
                    var slug = Regex.Replace(Field(task, "title").ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
                    var name = original.Length > 0 ? original : $"task-{Field(task, "num")}" +
                        (slug.Length == 0 ? "" : "-" + slug[..Math.Min(slug.Length, 40)]);
                    try
                    {
                        if (!await ShowAlertAsync("Start branch", $"Switch to {name} and move this task to In progress?", "Start", "Cancel") ||
                            !await AllowWorkInProgress(task, "doing"))
                            return;
                        DialogContent.IsEnabled = false;
                        await GitStatus.RunAsync(Field(source, "repoPath"), original.Length == 0 ? "Create branch" : "Switch branch", name, default);
                        if (!profile.IsUnlocked)
                            return;
                        SaveTask(owner.Id, taskId, owner.Id, Field(task, "title"), "doing", ProjectPriority(task),
                            (int?)task["estimate"] ?? 0, name);
                        CloseDialog();
                        RenderTasks();
                    }
                    catch (Exception error)
                    {
                        message.Text = error.Message;
                        ShowToast("Could not finish starting the task branch.", "fail");
                    }
                    finally { DialogContent.IsEnabled = true; }
                })));
        }

        save.Clicked += async (_, _) =>
        {
            var text = title.Text?.Trim() ?? "";
            message.Text = "";
            if (text.Length == 0) FieldError(title, "Enter a task title.");
            if (project.SelectedItem is not Choice) FieldError(project, "Choose a project.");
            if (status.SelectedIndex < 0) FieldError(status, "Choose a status.");
            if (text.Length == 0 || project.SelectedItem is not Choice target || status.SelectedIndex < 0)
                return;
            var state = TaskStates[status.SelectedIndex];
            save.IsEnabled = false;
            try
            {
                if (!await AllowWorkInProgress(task, state))
                    return;
                SaveTask(owner.Id, taskId, target.Id, text, state, priority.SelectedIndex,
                    TaskEstimates[Math.Max(0, estimate.SelectedIndex)]);
                CloseDialog();
                RenderTasks();
            }
            catch (Exception error)
            {
                message.Text = error.Message;
                ShowToast("Could not save task.", "fail");
            }
            finally { save.IsEnabled = true; }
        };
        var heading = task is null ? "New task" : $"T-{Field(task, "num")} · Edit task";
        ShowDialog(heading, [WorkspaceStyle.Field(title, "Task title"), DialogPair(project, status), DialogPair(priority, estimate),
            ..extra,
            message, footer]);
        FocusDialogField(title);
    }

    private static Grid DialogPair(View left, View right)
    {
        var grid = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)], ColumnSpacing = 12 };
        grid.Add(WorkspaceStyle.Field(left));
        grid.Add(WorkspaceStyle.Field(right), 1);
        return grid;
    }

    private void SaveTask(string fromId, string? taskId, string projectId, string title, string state, int priority,
        int estimate, string? branch = null)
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
        var startingBranch = !string.IsNullOrEmpty(branch);
        branch ??= fromId == projectId ? Field(task, "branch") : "";
        if (Field(task, "branch") != branch)
            task["branchAt"] = branch.Length == 0 ? 0 : now;
        task["branch"] = branch;
        ChangeTaskStatus(target, task, state, now);
        profile.SaveProjects(data);
        ShowToast(startingBranch ? "Git branch ready. Task updated." : taskId is null ? "Task added." : "Task updated.");
    }

    private Task<bool> AllowWorkInProgress(JsonObject? task, string state)
    {
        if (state != "doing" || (string?)task?["status"] == "doing")
            return Task.FromResult(true);
        var data = profile.ReadProjects();
        var limit = (int?)data["settings"]?["wip"] ?? 3;
        var current = Records(data, "projects").SelectMany(project => Records(project, "tasks"))
            .Count(item => Field(item, "status") == "doing");
        return limit <= 0 || current < limit ? Task.FromResult(true) :
            ShowAlertAsync("Work in progress limit", $"You already have {current} tasks in progress across all projects (limit {limit}).",
                "Move anyway", "Cancel");
    }

    private void QuickAddTask(string projectId)
    {
        var quick = new Entry { Placeholder = "Add to backlog…" };
        var feedback = new Label { Text = "", Style = Get("DialogMessage") };
        void Add()
        {
            var text = quick.Text?.Trim() ?? "";
            if (text.Length == 0)
            {
                FieldError(quick, "Enter a task title.");
                return;
            }
            try
            {
                SaveTask(projectId, null, projectId, text, "backlog", 1, 0, "");
                RenderTasks();
                quick.Text = "";
                feedback.Text = "";
                quick.Focus();
            }
            catch (Exception error)
            {
                feedback.Text = error.Message;
                ShowToast("Could not add task.", "fail");
            }
        }
        quick.Completed += (_, _) => Add();
        ShowDialog("Quick add to backlog", WorkspaceStyle.Field(quick, "Task title"), feedback,
            new HorizontalStackLayout { HorizontalOptions = LayoutOptions.End, Spacing = 8,
                Children = { ActionButton("Done", CloseDialog, "NavButton"), ActionButton("Add", Add, "DialogPrimary") } });
        FocusDialogField(quick);
    }
}
