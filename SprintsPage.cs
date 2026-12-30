using System.Globalization;
using System.Text.Json.Nodes;
using ProdKeeper.Core;

namespace ProdKeeper;

public sealed class SprintsPage : WorkspaceView
{
    private readonly EncryptedProfile profile;
    private readonly string projectId;
    private readonly VerticalStackLayout sprintCards = new() { Spacing = 6 };
    private readonly View history;

    private readonly Button startSprint = new() { Text = "Start sprint" };
    private readonly Button closeSprint = new() { Text = "Close sprint" };
    private readonly Label currentSprint = new() { FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center };

    public SprintsPage(ContentPage host, EncryptedProfile profile, string projectId) : base(host)
    {
        this.profile = profile;
        this.projectId = projectId;
        startSprint.Style = WorkspaceStyle.Get("PrimaryButton");
        closeSprint.Style = WorkspaceStyle.Get("PrimaryButton");
        startSprint.Clicked += Start;
        closeSprint.Clicked += Close;
        history = sprintCards;
        HeaderAction = new HorizontalStackLayout { Spacing = 8, Children = { startSprint, closeSprint } };
        Content = WorkspaceStyle.Stack(
            history);
        Refresh();
    }

    private JsonObject Project(JsonObject data) =>
        Items(data, "projects").First(project => ProjectOperations.Text(project, "id") == projectId);

    private static IEnumerable<JsonObject> Items(JsonObject owner, string collection) =>
        (owner[collection] as JsonArray ?? []).OfType<JsonObject>();

    private static JsonObject? Active(JsonObject project) =>
        Items(project, "sprints").LastOrDefault(sprint => sprint["closedAt"] is null);

    private void Refresh()
    {
        var project = Project(profile.ReadProjects());
        var active = Active(project);
        startSprint.IsVisible = active is null;
        closeSprint.IsVisible = active is not null;
        currentSprint.Text = active is null ? "" : $"Active · {ProjectOperations.Text(active, "name")}";
        currentSprint.IsVisible = active is not null;
        sprintCards.Children.Clear();
        foreach (var sprint in Items(project, "sprints").Reverse())
        {
            var name = ProjectOperations.Text(sprint, "name");
            var period = $"{ProjectOperations.Text(sprint, "start")} to {ProjectOperations.Text(sprint, "end")}";
            var tasks = Items(project, "tasks").Where(task =>
                ProjectOperations.Text(task, "sprintId") == ProjectOperations.Text(sprint, "id")).ToArray();
            var progress = sprint["stats"] is JsonObject stats
                ? $"{ProjectOperations.Text(stats, "done")}/{ProjectOperations.Text(stats, "total")} completed"
                : $"{tasks.Count(task => ProjectOperations.Text(task, "status") == "done")}/{tasks.Length} completed";
            var state = sprint["closedAt"] is null ? "Active" : "Closed";
            var title = new Label
            {
                Text = name,
                FontAttributes = FontAttributes.Bold,
                LineBreakMode = LineBreakMode.TailTruncation,
                VerticalOptions = LayoutOptions.Center
            };
            var status = WorkspaceStyle.Caption(state, 12);
            WorkspaceStyle.ApplyStatusColor(status, Label.TextColorProperty, state == "Active" ? "ok" : "fail");
            var summary = WorkspaceStyle.Caption($"{period}  ·  {progress}", 12);
            summary.LineBreakMode = LineBreakMode.TailTruncation;
            var meta = new Grid
            {
                ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) },
                ColumnSpacing = 8,
                Children = { status, summary },
                VerticalOptions = LayoutOptions.Center
            };
            Grid.SetColumn(summary, 1);
            var info = new VerticalStackLayout { Spacing = 4, Children = { title, meta } };
            var details = new Button { Text = "Details" };
            details.Clicked += (_, _) => ShowSprintDetails(sprint);
            var actions = new HorizontalStackLayout { Spacing = 8, VerticalOptions = LayoutOptions.Center, Children = { details } };
            var header = new Grid
            {
                ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
                RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto) },
                ColumnSpacing = 12
            };
            header.Add(info);
            header.Add(actions, 1);
            void ArrangeHeader()
            {
                var wide = header.Width >= 480;
                Grid.SetRow(actions, wide ? 0 : 1);
                Grid.SetColumn(actions, wide ? 1 : 0);
                Grid.SetColumnSpan(actions, wide ? 1 : 2);
                Grid.SetColumnSpan(info, wide ? 1 : 2);
                header.RowSpacing = wide ? 0 : 10;
                actions.HorizontalOptions = wide ? LayoutOptions.End : LayoutOptions.Start;
            }
            header.SizeChanged += (_, _) => ArrangeHeader();
            ArrangeHeader();
            var card = WorkspaceStyle.Section("", header);
            sprintCards.Children.Add(card);
        }
        history.IsVisible = sprintCards.Children.Count > 0;
    }

    private void ShowSprintDetails(JsonObject sprint)
    {
        var project = Project(profile.ReadProjects());
        var sprintId = ProjectOperations.Text(sprint, "id");
        var name = ProjectOperations.Text(sprint, "name");
        var tasks = Items(project, "tasks").Where(task => ProjectOperations.Text(task, "sprintId") == sprintId).ToArray();
        var done = tasks.Where(task => ProjectOperations.Text(task, "status") == "done").ToArray();
        var content = new VerticalStackLayout { Spacing = 6 };
        var doneLabel = new Label { Text = "Completed tasks", FontAttributes = FontAttributes.Bold };
        content.Children.Add(doneLabel);
        if (done.Length == 0)
            content.Children.Add(new Label { Text = "No completed tasks.", FontAttributes = FontAttributes.Italic });
        else
            foreach (var task in done)
                content.Children.Add(new Label { Text = $"• {ProjectOperations.Text(task, "title")}", LineBreakMode = LineBreakMode.WordWrap });
        var allLabel = new Label { Text = $"Total tasks: {tasks.Length} · Completed: {done.Length}", FontSize = 12 };
        content.Children.Add(allLabel);
        ShowDialog(name, new ScrollView { Content = content, MaximumHeightRequest = 400 }, WorkspaceStyle.Actions(ActionButton("Close", CloseDialog)));
    }

    private void Start(object? sender, EventArgs e)
    {
        if (Active(Project(profile.ReadProjects())) is not null)
            return;
        var name = new Entry();
        var goal = new Entry { Placeholder = "What should this sprint accomplish?" };
        var weeks = new Picker
        {
            ItemsSource = Enumerable.Range(1, 12).Select(n => n == 1 ? "1 week" : $"{n} weeks").ToArray(),
            SelectedIndex = 1
        };
        var submit = new Button { Text = "Start sprint" };
        submit.Clicked += async (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(name.Text))
            {
                name.Focus();
                WorkspaceStyle.FieldError(name, "Enter a sprint name.");
                return;
            }
            if (weeks.SelectedIndex < 0)
            {
                WorkspaceStyle.FieldError(weeks, "Choose a sprint duration.");
                return;
            }
            submit.IsEnabled = false;
            try { await StartSprintAsync(name.Text, goal.Text ?? "", weeks.SelectedIndex + 1); }
            finally { submit.IsEnabled = true; }
        };
        Edit("Start sprint", WorkspaceStyle.Stack(
            WorkspaceStyle.Field(name, "Sprint name"),
            WorkspaceStyle.Field(goal, "Sprint goal (optional)"),
            WorkspaceStyle.Field(weeks, "Duration"), EditorFooter(submit)));
        MainPage.FocusDialogField(name);
    }

    private async Task StartSprintAsync(string name, string goal, int duration)
    {
        try
        {
            var data = profile.ReadProjects();
            var project = Project(data);
            if (Active(project) is not null)
                throw new InvalidOperationException("This project already has an active sprint.");
            var limit = (int?)data["settings"]?["sprints"] ?? 1;
            var count = Items(data, "projects").Count(item => Active(item) is not null);
            if (limit > 0 && count >= limit &&
                !await ShowAlertAsync("Concurrent sprint limit", "There is already an active sprint in another project.", "Start sprint", "Cancel"))
                return;
            data = profile.ReadProjects();
            project = Project(data);
            if (Active(project) is not null)
                return;

            var sprints = (JsonArray)(project["sprints"] ??= new JsonArray());
            var id = Guid.NewGuid().ToString();
            sprints.Add(new JsonObject
            {
                ["id"] = id, ["name"] = name.Trim(), ["goal"] = goal.Trim(),
                ["start"] = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["end"] = DateTime.Today.AddDays(7 * duration).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["closedAt"] = null, ["stats"] = null
            });
            foreach (var task in Items(project, "tasks").Where(task =>
                         ProjectOperations.Text(task, "status") is "todo" or "doing" &&
                         ProjectOperations.Text(task, "sprintId").Length == 0))
                task["sprintId"] = id;
            profile.SaveProjects(data);
            FinishEdit();
            Refresh();
            ((MainPage)Host).ShowToast("Sprint started");
            (Host as MainPage)?.SyncAlerts();
        }
        catch (Exception error) { ShowError(error); }
    }

    private async void Close(object? sender, EventArgs e)
    {
        closeSprint.IsEnabled = false;
        try
        {
            var active = Active(Project(profile.ReadProjects()));
            if (active is null)
                return;
            var id = ProjectOperations.Text(active, "id");
            if (!await ShowAlertAsync("Close sprint", "Close the sprint and return unfinished tasks to the backlog?", "Close sprint", "Cancel")
                || !profile.IsUnlocked || !IsLoaded)
                return;
            CloseSprint(id);
            Refresh();
            ((MainPage)Host).ShowToast("Sprint closed");
            (Host as MainPage)?.SyncAlerts();
        }
        catch (Exception error) { (Host as MainPage)?.ShowToast(error.Message, "fail"); }
        finally { closeSprint.IsEnabled = true; }
    }

    private void CloseSprint(string id)
    {
        var data = profile.ReadProjects();
        var project = Project(data);
        var sprint = Active(project);
        if (sprint is null || ProjectOperations.Text(sprint, "id") != id)
            throw new InvalidOperationException("This sprint is no longer active.");
        var tasks = Items(project, "tasks").Where(task => ProjectOperations.Text(task, "sprintId") == id).ToArray();
        var completed = tasks.Where(task => ProjectOperations.Text(task, "status") == "done").ToArray();
        sprint["closedAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        sprint["stats"] = new JsonObject
        {
            ["total"] = tasks.Length, ["done"] = completed.Length,
            ["pts"] = tasks.Sum(task => (int?)task["estimate"] ?? 0),
            ["donePts"] = completed.Sum(task => (int?)task["estimate"] ?? 0)
        };
        foreach (var task in tasks.Except(completed))
        {
            task["sprintId"] = "";
            task["status"] = "backlog";
            task["startedAt"] = 0;
        }
        profile.SaveProjects(data);
    }
}
