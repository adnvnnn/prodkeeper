using System.Text.Json.Nodes;
using Microsoft.Maui.Storage;
using ProdKeeper.Core;
using static ProdKeeper.WorkspaceStyle;

namespace ProdKeeper;

public partial class MainPage
{
    private static readonly string[] TaskColumns = ["Backlog", "To do", "In progress", "Done"];
    private static readonly (string Key, string Label)[] ProjectTabs =
    [
        ("tasks", "Tasks"), ("git", "Git & branches"), ("deploy", "Deploy"), ("release", "Releases"),
        ("flags", "Feature flags"), ("db", "Databases"), ("backup", "Backup"), ("ci", "CI/CD"),
        ("vault", "Vault"), ("settings", "Settings"), ("status", "Live status")
    ];
    private readonly Dictionary<string, string> repositorySummary = [];
    private readonly Dictionary<(string Project, string Kind), (string Title, ProjectOperationsPage Console)> runningCommands = [];
    private readonly Dictionary<string, (Button Button, BoxView Indicator)> projectTabControls = [];
    private string projectTab = "tasks";
    private bool taskList;
    private int boardColumns;

    private static IEnumerable<JsonObject> Records(JsonObject data, string key) =>
        (data[key] as JsonArray ?? []).OfType<JsonObject>();

    private static string Field(JsonObject item, string key, string fallback = "") =>
        ProjectOperations.Text(item, key, fallback);

    private static Label Caption(string text, double size = 12.5)
    {
        var label = new Label { Text = text, FontSize = size };
        label.SetAppThemeColor(Label.TextColorProperty, Color.FromArgb("#62646D"), Color.FromArgb("#8E9099"));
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

    private void RefreshProjectCards()
    {
        ProjectCards.Children.Clear();
        if (!profile.IsUnlocked)
            return;

        var data = profile.ReadProjects();
        var projects = Records(data, "projects").OrderByDescending(ProjectPriority).ToArray();
        if (projects.Length == 0)
        {
            var empty = new VerticalStackLayout
            {
                Spacing = 12, HorizontalOptions = LayoutOptions.Center,
                Children =
                {
                    new Label { Text = "Add your first project", FontSize = 18, FontAttributes = FontAttributes.Bold, HorizontalTextAlignment = TextAlignment.Center },
                    Caption("Give each project its Git repository, site URL, deploy command, backup and CI."),
                    ActionButton("+ Add project", () => OnNewProject(null, EventArgs.Empty), "PrimaryButton")
                }
            };
            ProjectCards.Children.Add(Panel(empty, new Thickness(24, 38)));
            ProjectsActions.IsVisible = false;
            return;
        }

        var groups = projects.GroupBy(ProjectPriority).ToArray();
        foreach (var group in groups)
        {
            if (groups.Length > 1)
                ProjectCards.Children.Add(Caption(PriorityLabel(group.Key).ToUpperInvariant() + " PRIORITY", 11.5));
            var rows = new VerticalStackLayout();
            foreach (var project in group)
            {
                if (rows.Children.Count > 0)
                    rows.Children.Add(Divider());
                var id = Field(project, "id");
                var environments = Records(project, "envs").Select(item => Field(item, "name", Field(item, "url"))).ToArray();
                var status = repositorySummary.TryGetValue(id, out var summary) ? summary :
                    Field(project, "repoPath").Length == 0 && environments.Length == 0 ? "Not configured" : "Not checked";
                var deploy = Records(data, "history").FirstOrDefault(item =>
                    Field(item, "projectId") == id && Field(item, "kind") == "deploy");
                var deployText = deploy is not null && long.TryParse(Field(deploy, "start"), out var start) &&
                    start is > 0 and <= 253402300799999
                    ? $"Deployed {DateTimeOffset.FromUnixTimeMilliseconds(start).ToLocalTime():d}" : "";
                var row = new Grid
                {
                    ColumnDefinitions = [new(new GridLength(1.5, GridUnitType.Star)), new(GridLength.Star), new(GridLength.Auto)],
                    ColumnSpacing = 14, Padding = new Thickness(16, 14)
                };
                var name = new Label
                {
                    Text = Field(project, "name"), FontSize = 15.5, FontAttributes = FontAttributes.Bold,
                    LineBreakMode = LineBreakMode.TailTruncation
                };
                var statusLabel = Caption(status);
                statusLabel.LineBreakMode = LineBreakMode.TailTruncation;
                var priority = PriorityDot(ProjectPriority(project));
                var identity = new Grid { ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)], ColumnSpacing = 9 };
                identity.Add(priority);
                identity.Add(name, 1);
                row.Add(new VerticalStackLayout
                {
                    Spacing = 2,
                    VerticalOptions = LayoutOptions.Center,
                    Children = { identity, statusLabel }
                });
                var details = Caption(string.Join("  ·  ", environments.Append(deployText).Where(value => value.Length > 0)));
                details.VerticalOptions = LayoutOptions.Center;
                details.LineBreakMode = LineBreakMode.TailTruncation;
                row.Add(details, 1);
                var open = ActionButton("›", () => OpenProject(id), "NavButton");
                SemanticProperties.SetDescription(open, $"Open {name.Text}");
                row.Add(open, 2);
                var tap = new TapGestureRecognizer();
                tap.Tapped += (_, _) => OpenProject(id);
                row.GestureRecognizers.Add(tap);
                HoverRow(row);
                rows.Children.Add(row);
            }
            ProjectCards.Children.Add(Panel(rows));
        }
    }

    private static int ProjectPriority(JsonObject item) => Math.Clamp((int?)item["priority"] ?? 1, 0, 2);
    private static string PriorityLabel(int value) => value switch { 2 => "High", 0 => "Low", _ => "Normal" };

    private void OpenProject(string id)
    {
        if (Projects.ItemsSource is List<Choice> choices && choices.Find(choice => choice.Id == id) is { } choice)
        {
            Projects.SelectedItem = choice;
            taskList = false;
            ShowSection("Project");
        }
    }

    private async void OnRefreshProjects(object? sender, EventArgs e)
    {
        if (!profile.IsUnlocked)
            return;
        var projects = Records(profile.ReadProjects(), "projects").Where(project => Field(project, "repoPath").Length > 0);
        foreach (var project in projects)
        {
            if (!profile.IsUnlocked)
                return;
            try
            {
                var git = await GitStatus.ReadAsync(Field(project, "repoPath"), default);
                repositorySummary[Field(project, "id")] = git.Split('\n')[0].TrimStart('#', ' ');
            }
            catch (Exception error) { repositorySummary[Field(project, "id")] = error.Message; }
        }
        if (profile.IsUnlocked && section == "Projects")
            RefreshProjectCards();
    }

    private void RenderProjectDetails()
    {
        ProjectDetails.Children.Clear();
        var project = Find(profile.ReadProjects(), "projects", Projects.SelectedItem);
        if (project is null)
            return;

        var id = Field(project, "id");
        var repo = Field(project, "repoPath");
        var header = Actions(Caption(PriorityLabel(ProjectPriority(project)) + " priority"));
        foreach (var (label, kind) in new[] { ("Test", "test"), ("Build", "build"), ("Run", "run") })
        {
            var button = ActionButton(label, async () => await StartProjectCommand(id, kind, label));
            ToolTipProperties.SetText(button, $"{label} using the saved project command");
            AddHeaderButton(button);
        }
        AddHeaderButton(ActionButton("Refresh", () => OnRefreshProjects(null, EventArgs.Empty)));
        if (Directory.Exists(repo))
            AddHeaderButton(ActionButton("Folder", async () =>
            {
                try { await Microsoft.Maui.ApplicationModel.Launcher.Default.OpenAsync(new Uri(repo)); }
                catch (Exception error) { Status.Text = error.Message; }
            }));
        AddHeaderButton(ActionButton("Edit", ShowProjectEditor));
        ProjectActions.Content = header;
        PositionProjectActions(Width);

        void AddHeaderButton(Button button)
        {
            button.Margin = new Thickness(0, 0, 8, 4);
            header.Children.Add(button);
        }

        var tabs = new HorizontalStackLayout { Spacing = 18 };
        projectTabControls.Clear();
        foreach (var (key, label) in ProjectTabs)
        {
            var button = ActionButton(label, () => ShowProjectTab(key), "NavButton");
            var indicator = new BoxView { Style = Get("TabIndicator"), IsVisible = false };
            projectTabControls.Add(key, (button, indicator));
            tabs.Children.Add(new Grid { Children = { button, indicator } });
        }
        ProjectDetails.Children.Add(new Grid
        {
            Children =
            {
                Divider(),
                new ScrollView { Orientation = ScrollOrientation.Horizontal, HorizontalScrollBarVisibility = ScrollBarVisibility.Default, Content = tabs }
            }
        });
    }

    private void SetSectionContent(View? content)
    {
        if (SectionContent.Content is WorkspaceView previous)
            previous.Deactivate();
        SectionContent.Content = content;
        SectionContent.IsVisible = content is not null;
    }

    private void ShowProjectTab(string destination, string? operationKind = null)
    {
        if (Projects.SelectedItem is not Choice project)
            return;
        projectTab = destination;
        Status.Text = "";
        ProjectEditor.IsVisible = false;
        VaultEditor.IsVisible = false;
        TaskPanel.IsVisible = destination == "tasks";
        VaultPanel.IsVisible = destination == "vault";
        foreach (var (key, (button, indicator)) in projectTabControls)
        {
            var selected = key == destination || key == "tasks" && destination == "sprints";
            button.Style = Get(selected ? "SelectedTab" : "NavButton");
            indicator.IsVisible = selected;
        }

        var selectedProject = Find(profile.ReadProjects(), "projects", project);
        var repo = selectedProject is null ? "" : Field(selectedProject, "repoPath");
        SetSectionContent(destination switch
        {
            "tasks" or "vault" => null,
            "sprints" => Stack(Actions(ActionButton("← Tasks", () => ShowProjectTab("tasks"))),
                new SprintsPage(this, profile, project.Id)),
            "git" when repo.Length == 0 => Section("The git repository path is not set for this project",
                Actions(ActionButton("Set path", ShowProjectEditor, "PrimaryButton"))),
            "git" => new GitPage(this, repo),
            "release" or "ci" => new GitHubPage(this, profile, project.Id, destination == "release"),
            "flags" => new FeatureFlagsPage(this, profile, project.Id),
            "settings" => new ProjectOperationsPage(this, profile, project.Id, operationKind ?? "run", "project-settings"),
            "db" => new ProjectOperationsPage(this, profile, project.Id, "database-test", "database"),
            "deploy" => new ProjectOperationsPage(this, profile, project.Id, "deploy", "delivery"),
            "status" when selectedProject is not null => LiveStatus(selectedProject),
            _ => new ProjectOperationsPage(this, profile, project.Id, destination)
        });
        if (TaskPanel.IsVisible)
            RenderTasks();
        if (VaultPanel.IsVisible)
            RenderVault();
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

    private void RenderTasks()
    {
        if (profile.IsUnlocked)
            SyncAlerts();
        TaskOverview.Children.Clear();
        var data = profile.ReadProjects();
        if (section == "Tasks")
        {
            TaskOverview.Children.Add(Actions([..TaskFilterButtons(),
                ActionButton("+ New task", () => OpenTaskDialog(), "PrimaryButton")]));
            foreach (var item in Records(data, "projects"))
            {
                var pending = FilterTasks(Records(item, "tasks")).ToArray();
                if (pending.Length == 0)
                    continue;
                var group = new VerticalStackLayout { Spacing = 8 };
                var id = Field(item, "id");
                group.Children.Add(ActionButton(Field(item, "name") + "  ·  Board", () => OpenProject(id)));
                foreach (var task in pending)
                    group.Children.Add(TaskCard(task, id));
                TaskOverview.Children.Add(Panel(group, new Thickness(16)));
            }
            if (TaskOverview.Children.Count == 1)
                TaskOverview.Children.Add(Panel(Caption("No tasks"), new Thickness(24)));
            return;
        }

        var project = Find(data, "projects", Projects.SelectedItem);
        if (project is null)
            return;
        var projectId = Field(project, "id");
        TaskOverview.Children.Add(Actions(
            ActionButton("Board", () => { taskList = false; RenderTasks(); }, taskList ? "NavButton" : "SelectedTab"),
            ActionButton("List", () => { taskList = true; RenderTasks(); }, taskList ? "SelectedTab" : "NavButton"),
            ActionButton("Sprints", () => ShowProjectTab("sprints")),
            ActionButton("+ New task", () => OpenTaskDialog(projectId), "PrimaryButton")));
        var tasks = Records(project, "tasks").ToArray();
        if (taskList)
        {
            var list = new VerticalStackLayout { Spacing = 8, Children = { Actions(TaskFilterButtons().ToArray()), QuickAddTask(projectId) } };
            foreach (var task in FilterTasks(tasks))
                list.Children.Add(TaskCard(task, projectId));
            if (list.Children.Count == 2)
                list.Children.Add(Caption("Nothing here"));
            TaskOverview.Children.Add(Panel(list, new Thickness(16)));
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
            var content = new VerticalStackLayout { Spacing = 8, MinimumHeightRequest = 138 };
            var heading = Caption(TaskColumns[index].ToUpperInvariant(), 11.5);
            heading.FontAttributes = FontAttributes.Bold;
            var laneHeader = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], Margin = new Thickness(2, 2, 2, 4) };
            laneHeader.Add(heading);
            laneHeader.Add(Caption(matches.Length.ToString(), 11.5), 1);
            content.Children.Add(laneHeader);
            if (state == "backlog")
                content.Children.Add(QuickAddTask(projectId));
            foreach (var task in matches)
                content.Children.Add(TaskCard(task, projectId));
            var panel = Panel(content, new Thickness(10));
            panel.VerticalOptions = LayoutOptions.Start;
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
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        if (section == "Project")
            PositionProjectActions(width);
        if (DialogOverlay?.IsVisible == true)
            PositionDialog(width, height);
        if (profile?.IsUnlocked == true && section == "Project" && projectTab == "tasks" && !taskList && BoardColumns(width) != boardColumns)
            RenderTasks();
    }

    private void PositionProjectActions(double width)
    {
        var wrap = width is > 0 and < 760;
        Grid.SetRow(ProjectActions, wrap ? 1 : 0);
        Grid.SetColumn(ProjectActions, wrap ? 0 : 1);
        Grid.SetColumnSpan(ProjectActions, wrap ? 2 : 1);
        ProjectActions.Margin = wrap ? new Thickness(0, 10, 0, 0) : default;
        if (ProjectActions.Content is FlexLayout actions)
            actions.Wrap = wrap ? Microsoft.Maui.Layouts.FlexWrap.Wrap : Microsoft.Maui.Layouts.FlexWrap.NoWrap;
    }

    private static int BoardColumns(double width) => width switch { >= 1000 => 4, > 0 and < 600 => 1, _ => 2 };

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
        var details = new HorizontalStackLayout { Spacing = 6, Children = { PriorityDot(ProjectPriority(task)), Caption(metadata, 11) } };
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
        HoverCard(panel, cardBody);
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
            2 => ("#D62C3B", "#F0525F"),
            1 => ("#B56A00", "#E8A23A"),
            _ => ("#92949D", "#5C5E67")
        };
        dot.SetAppThemeColor(BoxView.ColorProperty, Color.FromArgb(light), Color.FromArgb(dark));
        return dot;
    }
}
