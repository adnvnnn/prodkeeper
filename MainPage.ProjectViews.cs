using System.Text.Json.Nodes;
using Microsoft.Maui.Controls.Shapes;
using Microsoft.Maui.Storage;
using ProdKeeper.Core;

namespace ProdKeeper;

public partial class MainPage
{
    private static readonly string[] TaskColumns = ["Backlog", "To do", "In progress", "Done"];
    private readonly Dictionary<string, string> repositorySummary = [];
    private bool taskList;
    private double boardWidth;

    private static IEnumerable<JsonObject> Records(JsonObject data, string key) =>
        (data[key] as JsonArray ?? []).OfType<JsonObject>();

    private static string Field(JsonObject item, string key, string fallback = "") =>
        ProjectOperations.Text(item, key, fallback);

    private static Border Panel(View child, Thickness padding = default, bool raised = false)
    {
        var card = new Border
        {
            Content = child, Padding = padding, StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(6) }
        };
        card.SetAppThemeColor(BackgroundColorProperty, Colors.White, Color.FromArgb(raised ? "#151518" : "#101012"));
        card.SetAppTheme<Brush>(Border.StrokeProperty, new SolidColorBrush(Color.FromArgb("#E5E5E9")),
            new SolidColorBrush(Color.FromArgb("#1E1E22")));
        return card;
    }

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
                {
                    var rule = new BoxView { HeightRequest = 1 };
                    rule.SetAppThemeColor(BoxView.ColorProperty, Color.FromArgb("#E5E5E9"), Color.FromArgb("#1E1E22"));
                    rows.Children.Add(rule);
                }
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
                    ColumnSpacing = 24, Padding = new Thickness(24, 15, 20, 15)
                };
                row.Add(new VerticalStackLayout
                {
                    Spacing = 2,
                    Children =
                    {
                        new Label { Text = Field(project, "name"), FontSize = 15.5, FontAttributes = FontAttributes.Bold },
                        Caption(status)
                    }
                });
                row.Add(Caption(string.Join("    ", environments.Select(name => "●  " + name))), 1);
                row.Add(Caption(deployText, 12), 2);
                var tap = new TapGestureRecognizer();
                tap.Tapped += (_, _) => OpenProject(id);
                row.GestureRecognizers.Add(tap);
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
        var header = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center };
        header.Children.Add(Caption(PriorityLabel(ProjectPriority(project)) + " priority"));
        foreach (var (label, kind) in new[] { ("Test", "test"), ("Build", "build"), ("Run", "run") })
            header.Children.Add(ActionButton(label, () => OpenOperations(id, kind), label == "Run" ? "PrimaryButton" : null));
        header.Children.Add(ActionButton("Refresh", () => OnRefreshProjects(null, EventArgs.Empty)));
        if (Directory.Exists(repo))
            header.Children.Add(ActionButton("Folder", async () =>
            {
                try { await Microsoft.Maui.ApplicationModel.Launcher.Default.OpenAsync(new Uri(repo)); }
                catch (Exception error) { Status.Text = error.Message; }
            }));
        header.Children.Add(ActionButton("Edit", () => ProjectEditor.IsVisible = true));
        ProjectDetails.Children.Add(header);

        var tabs = new HorizontalStackLayout { Spacing = 5 };
        tabs.Children.Add(ActionButton("Tasks", RenderTasks, "NavButton"));
        tabs.Children.Add(ActionButton("Git & branches", () => OnGitOperations(null, EventArgs.Empty), "NavButton"));
        tabs.Children.Add(ActionButton("Deploy", () => OpenOperations(id, "deploy"), "NavButton"));
        tabs.Children.Add(ActionButton("Releases", () => OnGitHub(null, EventArgs.Empty), "NavButton"));
        tabs.Children.Add(ActionButton("Feature flags", () => OnFeatureFlags(null, EventArgs.Empty), "NavButton"));
        tabs.Children.Add(ActionButton("Databases", () => OpenOperations(id, "database-test"), "NavButton"));
        tabs.Children.Add(ActionButton("Backup", () => OpenOperations(id, "backup"), "NavButton"));
        tabs.Children.Add(ActionButton("CI/CD", () => OnGitHub(null, EventArgs.Empty), "NavButton"));
        tabs.Children.Add(ActionButton("Vault", () => ShowSection("Vault"), "NavButton"));
        tabs.Children.Add(ActionButton("Settings", () => ProjectEditor.IsVisible = true, "NavButton"));
        tabs.Children.Add(ActionButton("Live status", () => OpenOperations(id, "health"), "NavButton"));
        ProjectDetails.Children.Add(new ScrollView
        {
            Orientation = ScrollOrientation.Horizontal, HorizontalScrollBarVisibility = ScrollBarVisibility.Never, Content = tabs
        });
    }

    private async void OpenOperations(string id, string kind) =>
        await Navigation.PushAsync(new ProjectOperationsPage(profile, id, kind));

    private void RenderTasks()
    {
        TaskOverview.Children.Clear();
        var data = profile.ReadProjects();
        if (section == "Tasks")
        {
            foreach (var item in Records(data, "projects"))
            {
                var pending = Records(item, "tasks").Where(task => Field(task, "status") != "done").ToArray();
                if (pending.Length == 0)
                    continue;
                var group = new VerticalStackLayout { Spacing = 8 };
                var id = Field(item, "id");
                group.Children.Add(ActionButton(Field(item, "name") + "  ·  Board", () => OpenProject(id)));
                foreach (var task in pending)
                    group.Children.Add(TaskCard(task, id));
                TaskOverview.Children.Add(Panel(group, new Thickness(16)));
            }
            if (TaskOverview.Children.Count == 0)
                TaskOverview.Children.Add(Panel(Caption("No tasks"), new Thickness(24)));
            return;
        }

        var project = Find(data, "projects", Projects.SelectedItem);
        if (project is null)
            return;
        var projectId = Field(project, "id");
        TaskOverview.Children.Add(new HorizontalStackLayout
        {
            Spacing = 8,
            Children =
            {
                ActionButton("Board", () => { taskList = false; RenderTasks(); }),
                ActionButton("List", () => { taskList = true; RenderTasks(); }),
                ActionButton("Sprints", () => OnSprints(null, EventArgs.Empty)),
                ActionButton("+ New task", OpenNewTask, "PrimaryButton")
            }
        });
        var tasks = Records(project, "tasks").ToArray();
        if (taskList)
        {
            var list = new VerticalStackLayout { Spacing = 8 };
            foreach (var task in tasks)
                list.Children.Add(TaskCard(task, projectId));
            if (tasks.Length == 0)
                list.Children.Add(Caption("Nothing here"));
            TaskOverview.Children.Add(Panel(list, new Thickness(16)));
            return;
        }

        var width = Width > 0 ? Width : 1080;
        var columns = width > 1100 ? 4 : 2;
        boardWidth = width;
        var board = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        for (var index = 0; index < columns; index++)
            board.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        for (var index = 0; index < 4 / columns; index++)
            board.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        for (var index = 0; index < TaskStates.Length; index++)
        {
            var state = TaskStates[index];
            var matches = tasks.Where(task => Field(task, "status", "todo") == state).ToArray();
            var content = new VerticalStackLayout { Spacing = 8, MinimumHeightRequest = 138 };
            content.Children.Add(Caption($"{TaskColumns[index].ToUpperInvariant()}   {matches.Length}", 11.5));
            foreach (var task in matches)
                content.Children.Add(TaskCard(task, projectId));
            if (state == "backlog")
                content.Children.Add(ActionButton("+ Add to backlog", OpenNewTask));
            var panel = Panel(content, new Thickness(10));
            panel.VerticalOptions = LayoutOptions.Start;
            var drop = new DropGestureRecognizer();
            drop.Drop += (_, args) =>
            {
                if (args.Data.Properties.TryGetValue("ProdKeeperTask", out var value) && value is string taskId)
                    MoveBoardTask(projectId, taskId, state);
            };
            panel.GestureRecognizers.Add(drop);
            board.Add(panel, index % columns, index / columns);
        }
        TaskOverview.Children.Add(board);
    }

    protected override void OnSizeAllocated(double width, double height)
    {
        base.OnSizeAllocated(width, height);
        if (profile?.IsUnlocked == true && section == "Project" && !taskList && (width > 1100) != (boardWidth > 1100))
            RenderTasks();
    }

    private View TaskCard(JsonObject task, string projectId)
    {
        var title = new Label { Text = Field(task, "title"), LineBreakMode = LineBreakMode.WordWrap };
        if (Field(task, "status") == "done")
            title.TextDecorations = TextDecorations.Strikethrough;
        var metadata = $"#{Field(task, "num")}   {PriorityLabel(ProjectPriority(task))}";
        if ((int?)task["estimate"] is > 0 and var estimate)
            metadata += $"   {estimate} pts";
        var body = new VerticalStackLayout { Spacing = 5, Children = { title, Caption(metadata, 11) } };
        var taskId = Field(task, "id");
        var panel = Panel(body, new Thickness(10, 9), raised: true);
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) =>
        {
            if (section == "Tasks")
                OpenProject(projectId);
            if (Tasks.ItemsSource is List<Choice> choices)
                Tasks.SelectedItem = choices.Find(task => task.Id == taskId);
            TaskEditor.IsVisible = true;
            TaskTitle.Focus();
        };
        panel.GestureRecognizers.Add(tap);
        if (section == "Project" && !taskList)
        {
            var drag = new DragGestureRecognizer();
            drag.DragStarting += (_, args) => args.Data.Properties["ProdKeeperTask"] = taskId;
            panel.GestureRecognizers.Add(drag);
        }
        return panel;
    }

    private static void ChangeTaskStatus(JsonObject task, string state, long now)
    {
        if (state == "doing" && (long?)task["startedAt"] is null or 0)
            task["startedAt"] = now;
        if (state != "doing")
            task["blocked"] = false;
        if (state != "done")
            task["doneAt"] = null;
        else if ((long?)task["doneAt"] is null or 0)
            task["doneAt"] = now;
        task["status"] = state;
    }

    private void MoveBoardTask(string projectId, string taskId, string state)
    {
        if (!profile.IsUnlocked || (Projects.SelectedItem as Choice)?.Id != projectId)
            return;
        try
        {
            var data = profile.ReadProjects();
            var project = Find(data, "projects", Projects.SelectedItem);
            var task = project is null ? null : Records(project, "tasks").FirstOrDefault(item => Field(item, "id") == taskId);
            if (task is null || Field(task, "status") == state)
                return;
            ChangeTaskStatus(task, state, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            profile.SaveProjects(data);
            if ((Tasks.SelectedItem as Choice)?.Id == taskId)
                OnTaskSelected(null, EventArgs.Empty);
            RenderTasks();
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private void OpenNewTask()
    {
        OnNewTask(null, EventArgs.Empty);
        TaskEditor.IsVisible = true;
        TaskTitle.Focus();
    }
}
