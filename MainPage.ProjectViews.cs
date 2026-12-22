using System.Text.Json.Nodes;
using Microsoft.Maui.Storage;
using ProdKeeper.Core;
using static ProdKeeper.WorkspaceStyle;

namespace ProdKeeper;

public partial class MainPage
{
    private static readonly string[] TaskColumns = ["Backlog", "To do", "In progress", "Done"];
    private readonly Dictionary<(string Project, string Kind), (string Title, ProjectOperationsPage Console)> runningCommands = [];
    private string projectTab = "overview";
    private bool taskList;
    private int boardColumns;

    private static IEnumerable<JsonObject> Records(JsonObject data, string key) =>
        (data[key] as JsonArray ?? []).OfType<JsonObject>();

    private static string Field(JsonObject item, string key, string fallback = "") =>
        ProjectOperations.Text(item, key, fallback);

    private static Label Caption(string text, double size = 12.5)
    {
        var label = new Label { Text = text, FontSize = size };
        label.SetAppThemeColor(Label.TextColorProperty, Color.FromArgb("#595959"), Color.FromArgb("#B9B9B9"));
        return label;
    }

    private Button ActionButton(string caption, Action action, string? style = null)
    {
        var button = new Button { Text = caption };
        if (style is not null && Application.Current?.Resources.TryGetValue(style, out var resource) == true)
            button.Style = (Style)resource;
        button.Clicked += (_, _) => action();
        return button;
    }

    private readonly HashSet<string> collapsedProjects = [];

    private void RefreshProjectCards()
    {
        ProjectCards.Children.Clear();
        if (!profile.IsUnlocked)
            return;

        var data = profile.ReadProjects();
        var projects = Records(data, "projects").OrderByDescending(ProjectPriority).ToArray();
        if (projects.Length == 0)
        {
            var create = ActionButton("Add first project", () => OnNewProject(null, EventArgs.Empty), "PrimaryButton");
            create.HorizontalOptions = LayoutOptions.Start;
            ProjectCards.Children.Add(create);
            ProjectsActions.IsVisible = false;
            return;
        }

        var lastDeploy = Records(data, "history").Where(item => Field(item, "kind") == "deploy")
            .ToLookup(item => Field(item, "projectId"));
        var tree = new ProjectHierarchy(projects);
        foreach (var root in tree.Roots)
        {
            var branch = new VerticalStackLayout();
            var hiddenBelow = int.MaxValue;
            foreach (var (project, depth) in tree.Branch(root))
            {
                if (depth > hiddenBelow)
                    continue;
                var id = Field(project, "id");
                var name = Field(project, "name");
                var children = tree.ChildCount(id);
                var collapsed = children > 0 && collapsedProjects.Contains(id);
                hiddenBelow = collapsed ? depth : int.MaxValue;
                var indent = Math.Min(depth, 6) * 20;
                var row = new Grid
                {
                    ColumnDefinitions = [new(36), new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto)],
                    Padding = new Thickness(10 + indent, depth == 0 ? 12 : 8, 12, depth == 0 ? 12 : 8),
                    ColumnSpacing = 6
                };
                if (depth > 0)
                {
                    var divider = Divider();
                    divider.Margin = new Thickness(indent + 12, 0, 12, 0);
                    branch.Children.Add(divider);
                }
                if (children > 0)
                {
                    var toggle = ActionButton(collapsed ? "\uE76C" : "\uE70D", () =>
                    {
                        if (!collapsedProjects.Remove(id))
                            collapsedProjects.Add(id);
                        RefreshProjectCards();
                    }, "NavButton");
                    toggle.Padding = 0;
                    toggle.FontFamily = "Segoe MDL2 Assets";
                    toggle.FontSize = 14;
                    SemanticProperties.SetDescription(toggle, $"{(collapsed ? "Expand" : "Collapse")} {name}, {children} subprojects");
                    row.Add(toggle);
                }
                else
                {
                    var icon = (DataTemplate)Resources[depth == 0 ? "ProjectIcon" : "SubprojectIcon"];
                    row.Add((View)icon.CreateContent());
                }

                var title = new Label
                {
                    Text = name, FontSize = depth == 0 ? 17 : 15,
                    FontAttributes = depth == 0 ? FontAttributes.Bold : FontAttributes.None,
                    LineBreakMode = LineBreakMode.TailTruncation
                };
                var details = new List<string>();
                if (depth > 6)
                    details.Add($"Level {depth + 1}  /  {tree.Path(id)}");
                details.Add(PriorityLabel(ProjectPriority(project)) + " priority");
                var environments = Records(project, "envs").Select(item => Field(item, "name", Field(item, "url")));
                details.AddRange(environments.Where(value => value.Length > 0));
                if (lastDeploy[id].FirstOrDefault() is { } deploy &&
                    long.TryParse(Field(deploy, "start"), out var start) && start is > 0 and <= 253402300799999)
                    details.Add($"Deployed {DateTimeOffset.FromUnixTimeMilliseconds(start).ToLocalTime():d}");
                var subtitle = Caption(string.Join("  ·  ", details), 12);
                subtitle.LineBreakMode = LineBreakMode.TailTruncation;
                var info = new VerticalStackLayout { Spacing = 3, VerticalOptions = LayoutOptions.Center, Children = { title, subtitle } };
                ToolTipProperties.SetText(info, tree.Path(id) + Environment.NewLine + subtitle.Text);
                var tap = new TapGestureRecognizer();
                tap.Tapped += (_, _) => OpenProject(id);
                info.GestureRecognizers.Add(tap);
                row.Add(info, 1);

                var add = ActionButton("+", () => OpenProjectEditor(null, id), "NavButton");
                var open = ActionButton("›", () => OpenProject(id), "NavButton");
                foreach (var button in new[] { add, open })
                {
                    button.WidthRequest = 36;
                    button.Padding = 0;
                    button.FontSize = 19;
                    var hint = button == add ? $"Add subproject to {name}" : $"Open {name}";
                    ToolTipProperties.SetText(button, hint);
                    SemanticProperties.SetDescription(button, hint);
                }
                row.Add(add, 2);
                row.Add(open, 3);
                branch.Children.Add(row);
            }
            ProjectCards.Children.Add(Panel(branch));
        }
    }

    private static int ProjectPriority(JsonObject item) => Math.Clamp((int?)item["priority"] ?? 1, 0, 2);
    private static string PriorityLabel(int value) => value switch { 2 => "High", 0 => "Low", _ => "Normal" };

    private void OpenProject(string id) => LoadView("Project", data =>
    {
        if (Projects.ItemsSource is List<Choice> choices && choices.Find(choice => choice.Id == id) is { } choice)
        {
            Projects.SelectedItem = choice;
            taskList = false;
            ShowSection("Project", data: data);
        }
    });

    private void RenderProjectDetails(JsonObject data)
    {
        var project = Find(data, "projects", Projects.SelectedItem);
        if (project is null)
            return;

        var id = Field(project, "id");
        var parentId = ProjectHierarchy.Parent(project);
        SectionTitle.Text = Field(project, "name");
        ProjectPath.Text = parentId.Length == 0 ? "Projects" :
            "Projects  /  " + new ProjectHierarchy(Records(data, "projects")).Path(parentId);
        var repo = Field(project, "repoPath");

        var commands = new HorizontalStackLayout { Spacing = 8 };
        foreach (var command in new[] { "Run", "Build", "Test" })
        {
            var button = ActionButton(command, async () =>
                await StartProjectCommand(id, command.ToLowerInvariant(), command),
                command == "Run" ? "PrimaryButton" : "StandardButton");
            var icon = new FontImageSource
            {
                FontFamily = "Segoe MDL2 Assets", Size = 15,
                Glyph = command switch { "Run" => "", "Build" => "", _ => "" }
            };
            icon.SetAppThemeColor(FontImageSource.ColorProperty, command == "Run" ? Colors.White : Colors.Black, Colors.White);
            button.ImageSource = icon;
            button.ContentLayout = new Button.ButtonContentLayout(Button.ButtonContentLayout.ImagePosition.Left, 7);
            commands.Children.Add(button);
        }
        var actions = ActionButton("…", async () =>
        {
            var options = new List<string> { "Edit project", "New subproject" };
            if (parentId.Length > 0)
                options.Add("Open parent");
            if (Directory.Exists(repo))
                options.Add("Open folder");
            var choice = await DisplayActionSheetAsync(Field(project, "name"), "Cancel", null, options.ToArray());
            if (!profile.IsUnlocked || section != "Project" || (Projects.SelectedItem as Choice)?.Id != id)
                return;
            switch (choice)
            {
                case "New subproject": OpenProjectEditor(null, id); break;
                case "Open parent": OpenProject(parentId); break;
                case "Edit project": ShowProjectEditor(); break;
                case "Open folder":
                    try { await Microsoft.Maui.ApplicationModel.Launcher.Default.OpenAsync(new Uri(repo)); }
                    catch (Exception error) { Status.Text = error.Message; }
                    break;
            }
        }, "NavButton");
        ToolTipProperties.SetText(actions, "More project actions");
        SemanticProperties.SetDescription(actions, "More project actions");
        commands.Children.Add(actions);
        ProjectActions.Content = commands;
        AlignToolbar(ProjectActions.Content);
        PositionProjectActions(Width);
    }

    private void SetSectionContent(View? content)
    {
        if (SectionContent.Content is WorkspaceView previous)
            previous.Deactivate();
        SectionContent.Content = content;
        SectionContent.IsVisible = content is not null;
    }

    private void ShowProjectTab(string destination, string? operationKind = null, string? selectedConfig = null, JsonObject? data = null)
    {
        if (Projects.SelectedItem is not Choice project)
            return;
        CancelPendingView();
        projectTab = destination;
        Remember(new Visit("Project", project.Id, destination, operationKind, selectedConfig, ListMode: taskList));
        Status.Text = "";
        ProjectEditor.IsVisible = false;
        VaultEditor.IsVisible = false;
        TaskPanel.IsVisible = destination == "tasks";
        VaultPanel.IsVisible = destination == "vault";
        DashboardBack.IsVisible = destination != "overview";
        ProjectPath.IsVisible = destination == "overview";

        var selectedProject = destination is "git" or "status" ? Find(data ?? profile.ReadProjects(), "projects", project) : null;
        var repo = selectedProject is null ? "" : Field(selectedProject, "repoPath");
        SetSectionContent(destination switch
        {
            "overview" => ProjectDashboard(project.Id, data),
            "tasks" or "vault" => null,
            "sprints" => new SprintsPage(this, profile, project.Id),
            "git" when repo.Length == 0 => Section("The git repository path is not set for this project",
                Actions(ActionButton("Set path", ShowProjectEditor, "PrimaryButton"))),
            "git" => new GitPage(this, repo),
            "release" or "ci" => new GitHubPage(this, profile, project.Id, destination == "release"),
            "flags" => new FeatureFlagsPage(this, profile, project.Id),
            "settings" => new ProjectOperationsPage(this, profile, project.Id, operationKind ?? "run", "project-settings"),
            "db" => new ProjectOperationsPage(this, profile, project.Id, operationKind ?? "dbupdate", "database", selectedConfig: selectedConfig),
            "deploy" => new ProjectOperationsPage(this, profile, project.Id, "deploy", "delivery"),
            "status" when selectedProject is not null => LiveStatus(selectedProject),
            _ => new ProjectOperationsPage(this, profile, project.Id, destination)
        });
        if (TaskPanel.IsVisible)
            RenderTasks(data);
        if (VaultPanel.IsVisible)
            RenderVault(data);
        else
            VaultRows.Children.Clear();
        _ = MainScroll.ScrollToAsync(0, 0, false);
    }

    private async Task StartProjectCommand(string projectId, string kind, string label)
    {
        var key = (projectId, kind);
        if (runningCommands.TryGetValue(key, out var current))
        {
            ShowDialog(current.Title, current.Console);
            return;
        }
        var project = Find(profile.ReadProjects(), "projects", Projects.SelectedItem);
        if (project is null)
            return;
        if (project[kind] is not JsonObject command || string.IsNullOrWhiteSpace(Field(command, "command")))
        {
            ShowProjectTab("settings", kind);
            Status.Text = $"Set the {label.ToLowerInvariant()} command first.";
            return;
        }

        var title = $"{label}: {Field(project, "name")}";
        var console = new ProjectOperationsPage(this, profile, projectId, kind, consoleOnly: true);
        runningCommands.Add(key, (title, console));
        RunningButton.IsVisible = true;
        try
        {
            ShowDialog(title, console);
            await console.RunOperationAsync();
        }
        catch (Exception error) { Status.Text = error.Message; }
        finally
        {
            runningCommands.Remove(key);
            RunningButton.IsVisible = runningCommands.Count > 0;
            if (profile.IsUnlocked && section == "History")
                RenderHistory();
        }
    }

    private void OnOpenRunning(object? sender, EventArgs e)
    {
        if (runningCommands.Count > 0)
        {
            var command = runningCommands.Values.First();
            ShowDialog(command.Title, command.Console);
        }
    }

    private (long Revision, string? Project, string Filter, bool List, int Columns, long Minute) taskKey;

    private (long, string?, string, bool, int, long) CurrentTaskKey(bool project)
    {
        var board = project && !taskList;
        return (profile.Revision, project ? (Projects.SelectedItem as Choice)?.Id : null,
            taskFilter, project && taskList, board ? BoardColumns(Width) : 0,
            board ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60 : 0);
    }

    private int taskGeneration;
    private void RenderTasks(JsonObject? snapshot = null)
    {
        if (profile.IsUnlocked)
            SyncAlerts();
        var key = CurrentTaskKey(section == "Project");
        if (taskKey == key && TaskOverview.Children.Count > 0)
            return;
        var generation = ++taskGeneration;
        taskKey = default;
        var cards = new Queue<Action>();
        void DisplayCards() => RenderRows(cards,
            () => generation == taskGeneration && TaskPanel.IsVisible,
            () => taskKey = key);
        TaskOverview.Children.Clear();
        var data = snapshot ?? profile.ReadProjects();
        if (section == "Tasks")
        {
            TaskOverview.Children.Add(Toolbar(Actions(TaskFilterButtons().ToArray()),
                ActionButton("+ New task", () => OpenTaskDialog(), "PrimaryButton")));
            var groups = new List<(View Panel, int Count)>();
            foreach (var item in Records(data, "projects"))
            {
                var pending = FilterTasks(Records(item, "tasks")).ToArray();
                if (pending.Length == 0)
                    continue;
                var group = new VerticalStackLayout { Spacing = 8 };
                var id = Field(item, "id");
                var header = new Grid
                {
                    ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)],
                    ColumnSpacing = 8
                };
                var name = Field(item, "name");
                var title = new Label { Text = name, FontAttributes = FontAttributes.Bold,
                    VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.TailTruncation };
                ToolTipProperties.SetText(title, name);
                header.Add(title);
                header.Add(ActionButton("Open board  ›", () => OpenProject(id), "NavButton"), 1);
                group.Children.Add(header);
                foreach (var task in pending)
                    cards.Enqueue(() => group.Children.Add(TaskCard(task, id)));
                groups.Add((Panel(group, new Thickness(12)), pending.Length));
            }
            if (groups.Count > 0)
                TaskOverview.Children.Add(TaskColumnsView(groups));
            else
                TaskOverview.Children.Add(Caption("No tasks match this filter."));
            DisplayCards();
            return;
        }

        var project = Find(data, "projects", Projects.SelectedItem);
        if (project is null)
            return;
        var projectId = Field(project, "id");
        TaskOverview.Children.Add(Toolbar(Actions(
            ActionButton("Board", () => SwitchTasks(list: false), taskList ? "NavButton" : "SelectedTab"),
            ActionButton("List", () => SwitchTasks(list: true), taskList ? "SelectedTab" : "NavButton")),
            new HorizontalStackLayout
            {
                Spacing = 8,
                Children =
                {
                    ActionButton("Quick add", () => QuickAddTask(projectId), "NavButton"),
                    ActionButton("+ New task", () => OpenTaskDialog(projectId), "PrimaryButton")
                }
            }));
        var tasks = Records(project, "tasks").ToArray();
        if (taskList)
        {
            var list = new VerticalStackLayout { Spacing = 8, Children = { Actions(TaskFilterButtons().ToArray()) } };
            foreach (var task in FilterTasks(tasks))
                cards.Enqueue(() => list.Children.Add(TaskCard(task, projectId)));
            if (cards.Count == 0)
                list.Children.Add(Caption("No tasks match this filter."));
            TaskOverview.Children.Add(Panel(list, new Thickness(16)));
            DisplayCards();
            return;
        }

        var columns = BoardColumns(Width);
        boardColumns = columns;
        var board = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        var sprint = Records(project, "sprints").LastOrDefault(item => item["closedAt"] is null);
        var recent = DateTimeOffset.UtcNow.AddDays(-7).ToUnixTimeMilliseconds();
        for (var index = 0; index < columns; index++)
            board.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        for (var index = 0; index < 4 / columns; index++)
            board.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (var index = 0; index < TaskStates.Length; index++)
        {
            var state = TaskStates[index];
            var matches = tasks.Where(task => Field(task, "status", "todo") == state && (state != "done" ||
                (sprint is null ? (long?)task["doneAt"] > recent : Field(task, "sprintId") == Field(sprint, "id")))).ToArray();
            var content = new VerticalStackLayout { Spacing = 10 };
            var heading = new Label { Text = TaskColumns[index], FontAttributes = FontAttributes.Bold };
            var laneHeader = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], Margin = new Thickness(2, 2, 2, 4) };
            laneHeader.Add(heading);
            laneHeader.Add(Caption(matches.Length.ToString(), 11.5), 1);
            content.Children.Add(laneHeader);
            content.Children.Add(Divider());
            if (matches.Length == 0)
                content.Children.Add(Caption("No tasks"));
            foreach (var task in matches)
                cards.Enqueue(() => content.Children.Add(TaskCard(task, projectId)));
            var panel = Panel(content, new Thickness(14, 12));
            var drop = new DropGestureRecognizer();
            drop.Drop += async (_, args) =>
            {
                if (!args.Handled && args.Data.Properties.TryGetValue("ProdKeeperTask", out var value) && value is string taskId)
                {
                    args.Handled = true;
                    await MoveTask(projectId, taskId, state);
                }
            };
            panel.GestureRecognizers.Add(drop);
            board.Add(panel, index % columns, index / columns);
        }
        TaskOverview.Children.Add(board);
        DisplayCards();
    }

    private static Grid TaskColumnsView(List<(View Panel, int Count)> groups)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        var left = new VerticalStackLayout { Spacing = 12, VerticalOptions = LayoutOptions.Start };
        var right = new VerticalStackLayout { Spacing = 12, VerticalOptions = LayoutOptions.Start };
        grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(0)));
        grid.Add(left);
        grid.Add(right, 1);
        bool? split = null;

        void ArrangeGroups()
        {
            var wide = grid.Width >= 2 * 420 + 12;
            if (wide == split)
                return;
            split = wide;
            left.Children.Clear();
            right.Children.Clear();
            grid.ColumnSpacing = wide ? 12 : 0;
            grid.ColumnDefinitions[1].Width = wide ? GridLength.Star : new GridLength(0);
            var balance = 0;
            foreach (var (panel, count) in groups)
            {
                // Estimate one extra task-height for each project header.
                var useLeft = !wide || balance <= 0;
                (useLeft ? left : right).Children.Add(panel);
                balance += useLeft ? count + 1 : -(count + 1);
            }
        }

        ArrangeGroups();
        grid.SizeChanged += (_, _) => ArrangeGroups();
        return grid;
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        if (ProjectsActions is not null)
        {
            const double maxWorkspaceWidth = 1200;
            var margin = new Thickness(Math.Max(0, (width - maxWorkspaceWidth) / 2), 0);
            TopBar.Margin = WorkspaceShell.Margin = margin;
            PositionProjectActions(Math.Min(width, maxWorkspaceWidth));
        }
        if (DialogOverlay?.IsVisible == true)
            PositionDialog(width, height);
        if (profile?.IsUnlocked == true && section == "Project" && projectTab == "tasks" && !taskList && BoardColumns(width) != boardColumns)
            RenderTasks();
    }

    private void PositionProjectActions(double width)
    {
        var wrap = width is > 0 and < 680;
        Grid.SetColumnSpan(SectionHeading, wrap ? 2 : 1);
        Grid.SetRow(ProjectsActions, wrap ? 1 : 0);
        Grid.SetColumn(ProjectsActions, wrap ? 0 : 1);
        Grid.SetColumnSpan(ProjectsActions, wrap ? 2 : 1);
        ProjectsActions.Margin = wrap ? new Thickness(0, 10, 0, 0) : default;
        Grid.SetRow(ProjectActions, wrap ? 1 : 0);
        Grid.SetColumn(ProjectActions, wrap ? 0 : 1);
        Grid.SetColumnSpan(ProjectActions, wrap ? 2 : 1);
        ProjectActions.Margin = wrap ? new Thickness(0, 10, 0, 0) : default;
    }

    private static int BoardColumns(double width) => width switch { >= 980 => 4, > 0 and < 600 => 1, _ => 2 };

    private View TaskCard(JsonObject task, string projectId)
    {
        var state = Field(task, "status");
        var taskId = Field(task, "id");
        var isDone = state == "done";
        var title = new Label { Text = Field(task, "title"), LineBreakMode = LineBreakMode.WordWrap };
        if (isDone)
            title.TextDecorations = TextDecorations.Strikethrough;
        var metadata = $"T-{Field(task, "num")}  ·  {PriorityLabel(ProjectPriority(task))}";
        if ((int?)task["estimate"] is > 0 and var estimate)
            metadata += $"   {estimate} pts";
        if ((bool?)task["blocked"] == true)
            metadata += "  ·  Blocked";
        var details = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 6 };
        details.Add(PriorityDot(ProjectPriority(task)));
        details.Add(Caption(metadata, 11.5), 1);
        var body = new VerticalStackLayout { Spacing = 5, Children = { title, details } };
        var toggle = ActionButton(isDone ? "✓" : "\u00A0", async () => await MoveTask(projectId, taskId, isDone ? "todo" : "done"), "TaskCheck");
        var toggleLabel = isDone ? "Reopen" : "Mark done";
        SemanticProperties.SetDescription(toggle, toggleLabel);
        ToolTipProperties.SetText(toggle, toggleLabel);
        var cardBody = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 8 };
        cardBody.Add(toggle);
        cardBody.Add(body, 1);
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => OpenTaskDialog(projectId, taskId);
        body.GestureRecognizers.Add(tap);
        var panel = Panel(cardBody, new Thickness(10, 9), raised: true);
        if (section == "Project" && !taskList)
        {
            var drag = new DragGestureRecognizer();
            drag.DragStarting += (_, args) => args.Data.Properties["ProdKeeperTask"] = taskId;
            body.GestureRecognizers.Add(drag);
            var before = new BoxView { Style = Get("TabIndicator"), VerticalOptions = LayoutOptions.Start, IsVisible = false };
            var after = new BoxView { Style = Get("TabIndicator"), IsVisible = false };
            var card = new Grid { Children = { panel, before, after } };
            var drop = new DropGestureRecognizer();
            drop.DragOver += (_, args) =>
            {
                if (!args.Data.Properties.TryGetValue("ProdKeeperTask", out var value) || value is not string source || source == taskId)
                    return;
                var below = args.GetPosition(card) is { } position && position.Y >= card.Height / 2;
                before.IsVisible = !below;
                after.IsVisible = below;
            };
            drop.DragLeave += (_, _) => before.IsVisible = after.IsVisible = false;
            drop.Drop += async (_, args) =>
            {
                before.IsVisible = after.IsVisible = false;
                if (!args.Data.Properties.TryGetValue("ProdKeeperTask", out var value) || value is not string source)
                    return;
                args.Handled = true;
                if (source != taskId)
                    await MoveTask(projectId, source, state, taskId, args.GetPosition(card) is { } position && position.Y >= card.Height / 2);
            };
            card.GestureRecognizers.Add(drop);
            return card;
        }
        return panel;
    }

    private static void ChangeTaskStatus(JsonObject project, JsonObject task, string state, long now)
    {
        if (state == "doing" && (long?)task["startedAt"] is null or 0)
            task["startedAt"] = now;
        if (state != "doing")
            task["blocked"] = false;
        if (state != "done")
            task["doneAt"] = null;
        else if ((long?)task["doneAt"] is null or 0)
            task["doneAt"] = now;
        if (state == "backlog")
            task["sprintId"] = "";
        else if (Field(task, "sprintId").Length == 0)
        {
            var sprint = Records(project, "sprints").LastOrDefault(item => item["closedAt"] is null);
            task["sprintId"] = sprint is null ? "" : Field(sprint, "id");
        }
        task["status"] = state;
    }

    private async Task MoveTask(string projectId, string taskId, string state, string? anchorId = null, bool after = false)
    {
        if (!profile.IsUnlocked)
            return;
        try
        {
            var data = profile.ReadProjects();
            var project = Records(data, "projects").FirstOrDefault(item => Field(item, "id") == projectId);
            var tasks = project?["tasks"] as JsonArray;
            var task = tasks?.OfType<JsonObject>().FirstOrDefault(item => Field(item, "id") == taskId);
            if (task is null || Field(task, "status") == state && anchorId is null)
                return;
            if (!await AllowWorkInProgress(task, state) || !profile.IsUnlocked)
                return;
            var latest = profile.ReadProjects();
            project = Records(latest, "projects").FirstOrDefault(item => Field(item, "id") == projectId);
            tasks = project?["tasks"] as JsonArray;
            task = tasks?.OfType<JsonObject>().FirstOrDefault(item => Field(item, "id") == taskId);
            if (task is null)
                return;
            ChangeTaskStatus(project!, task, state, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            tasks!.Remove(task);
            var anchor = tasks.OfType<JsonObject>().FirstOrDefault(item => Field(item, "id") == anchorId);
            var last = tasks.OfType<JsonObject>().LastOrDefault(item => Field(item, "status") == state);
            var position = anchor is not null ? tasks.IndexOf(anchor) + (after ? 1 : 0) : last is null ? tasks.Count : tasks.IndexOf(last) + 1;
            tasks.Insert(position, task);
            profile.SaveProjects(latest);
            if (TaskPanel.IsVisible)
                RenderTasks();
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private static BoxView PriorityDot(int priority)
    {
        var dot = new BoxView { WidthRequest = 7, HeightRequest = 7, CornerRadius = 4, VerticalOptions = LayoutOptions.Center };
        var (light, dark) = priority switch
        {
            2 => ("#181818", "#FAFAFA"),
            1 => ("#505050", "#C4C4C4"),
            _ => ("#969696", "#5F5F5F")
        };
        dot.SetAppThemeColor(BoxView.ColorProperty, Color.FromArgb(light), Color.FromArgb(dark));
        return dot;
    }
}
