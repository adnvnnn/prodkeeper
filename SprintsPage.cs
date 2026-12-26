using System.Globalization;
using System.Text.Json.Nodes;
using ProdKeeper.Core;

namespace ProdKeeper;

public sealed class SprintsPage : WorkspaceView
{
    private readonly EncryptedProfile profile;
    private readonly string projectId;
    private readonly Label summary = new();

    private readonly Button startSprint = new() { Text = "Start sprint" };
    private readonly Button closeSprint = new() { Text = "Close sprint" };
    private readonly Label currentSprint = new() { VerticalOptions = LayoutOptions.Center };

    public SprintsPage(ContentPage host, EncryptedProfile profile, string projectId) : base(host)
    {
        this.profile = profile;
        this.projectId = projectId;
        startSprint.Style = WorkspaceStyle.Get("PrimaryButton");
        startSprint.Clicked += Start;
        closeSprint.Clicked += Close;
        Content = WorkspaceStyle.Stack(
            WorkspaceStyle.Toolbar(currentSprint, new HorizontalStackLayout { Children = { startSprint, closeSprint } }),
            WorkspaceStyle.Section("Sprint history", summary));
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
        currentSprint.Text = active is null ? "No active sprint" : $"Active · {ProjectOperations.Text(active, "name")}";
        var lines = Items(project, "sprints").Reverse().Select(sprint =>
        {
            var name = ProjectOperations.Text(sprint, "name");
            var period = $"{ProjectOperations.Text(sprint, "start")} to {ProjectOperations.Text(sprint, "end")}";
            var tasks = Items(project, "tasks").Where(task =>
                ProjectOperations.Text(task, "sprintId") == ProjectOperations.Text(sprint, "id")).ToArray();
            var progress = sprint["stats"] is JsonObject stats
                ? $"{ProjectOperations.Text(stats, "done")}/{ProjectOperations.Text(stats, "total")} completed"
                : $"{tasks.Count(task => ProjectOperations.Text(task, "status") == "done")}/{tasks.Length} completed";
            var state = sprint["closedAt"] is null ? "Active" : "Closed";
            return $"{name} · {state} · {period} · {progress}\n{ProjectOperations.Text(sprint, "goal")}";
        });
        summary.Text = string.Join("\n\n", lines);
        if (summary.Text.Length == 0)
            summary.Text = "No sprints yet.";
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
        var submit = new Button { Text = "Start sprint", Style = WorkspaceStyle.Get("DialogPrimary") };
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
            WorkspaceStyle.Field(weeks, "Duration"), SprintFooter(submit)));
        MainPage.FocusDialogField(name);
    }

    private HorizontalStackLayout SprintFooter(Button submit)
    {
        var cancel = CommandButton("Cancel", FinishEdit);
        cancel.Style = WorkspaceStyle.Get("NavButton");
        return new HorizontalStackLayout
        {
            HorizontalOptions = LayoutOptions.End, Spacing = 8,
            Children = { cancel, submit }
        };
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
                !await Host.DisplayAlertAsync("Concurrent sprint limit", "There is already an active sprint in another project.", "Start sprint", "Cancel"))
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
                ["closedAt"] = null, ["retro"] = null, ["stats"] = null
            });
            foreach (var task in Items(project, "tasks").Where(task =>
                         ProjectOperations.Text(task, "status") is "todo" or "doing" &&
                         ProjectOperations.Text(task, "sprintId").Length == 0))
                task["sprintId"] = id;
            profile.SaveProjects(data);
            FinishEdit();
            Refresh();
            (Host as MainPage)?.SyncAlerts();
        }
        catch (Exception error) { ShowError(error); }
    }

    private void Close(object? sender, EventArgs e)
    {
        var active = Active(Project(profile.ReadProjects()));
        if (active is null)
            return;

        var id = ProjectOperations.Text(active, "id");
        var well = new Editor { HeightRequest = 80 };
        var improve = new Editor { HeightRequest = 80 };
        var actions = new Editor { HeightRequest = 80 };
        var submit = new Button { Text = "Close sprint", Style = WorkspaceStyle.Get("DialogPrimary") };
        submit.Clicked += async (_, _) =>
        {
            submit.IsEnabled = false;
            try
            {
                if (!await Host.DisplayAlertAsync("Close sprint", "Close the sprint and return unfinished tasks to the backlog?", "Close sprint", "Cancel")
                    || !profile.IsUnlocked || !submit.IsLoaded)
                    return;
                CloseSprint(id, well.Text ?? "", improve.Text ?? "", actions.Text ?? "");
                FinishEdit();
                Refresh();
                (Host as MainPage)?.SyncAlerts();
            }
            catch (Exception error) { ShowError(error); }
            finally { submit.IsEnabled = true; }
        };
        Edit("Sprint retrospective", WorkspaceStyle.Stack(
            WorkspaceStyle.Field(well, "What went well?"),
            WorkspaceStyle.Field(improve, "What should improve?"),
            WorkspaceStyle.Field(actions, "What should happen next?"),
            SprintFooter(submit)));
        MainPage.FocusDialogField(well);
    }

    private void CloseSprint(string id, string well, string improve, string actions)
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
        sprint["retro"] = new JsonObject { ["well"] = well.Trim(), ["improve"] = improve.Trim(), ["actions"] = actions.Trim() };
        foreach (var task in tasks.Except(completed))
        {
            task["sprintId"] = "";
            task["status"] = "backlog";
            task["startedAt"] = 0;
        }
        profile.SaveProjects(data);
    }
}
