using System.Globalization;
using System.Text.Json.Nodes;
using ProdKeeper.Core;

namespace ProdKeeper;

public sealed class SprintsPage : WorkspaceView
{
    private readonly EncryptedProfile profile;
    private readonly string projectId;
    private readonly Label summary = new();
    private readonly Label status = new();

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
            WorkspaceStyle.Section("Sprint history", summary, status));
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

    private async void Start(object? sender, EventArgs e)
    {
        if (Active(Project(profile.ReadProjects())) is not null)
        {
            status.Text = "Close the active sprint first.";
            return;
        }
        var name = await Host.DisplayPromptAsync("Start sprint", "Sprint name");
        if (string.IsNullOrWhiteSpace(name))
            return;
        var goal = await Host.DisplayPromptAsync("Sprint goal", "What should this sprint accomplish?");
        if (goal is null)
            return;
        var weeks = await Host.DisplayPromptAsync("Sprint duration", "Number of weeks", keyboard: Keyboard.Numeric, initialValue: "2");
        if (!int.TryParse(weeks, out var duration) || duration is < 1 or > 12)
        {
            status.Text = "Enter a duration from 1 to 12 weeks.";
            return;
        }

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
            Refresh();
            (Host as MainPage)?.SyncAlerts();
            status.Text = "Sprint started.";
        }
        catch (Exception error) { status.Text = error.Message; }
    }

    private async void Close(object? sender, EventArgs e)
    {
        var active = Active(Project(profile.ReadProjects()));
        if (active is null)
        {
            status.Text = "There is no active sprint.";
            return;
        }

        var well = await Host.DisplayPromptAsync("Sprint retrospective", "What went well?");
        if (well is null)
            return;
        var improve = await Host.DisplayPromptAsync("Sprint retrospective", "What should improve?");
        if (improve is null)
            return;
        var actions = await Host.DisplayPromptAsync("Sprint retrospective", "What should happen next?");
        if (actions is null ||
            !await Host.DisplayAlertAsync("Close sprint", "Close the sprint and return unfinished tasks to the backlog?", "Close sprint", "Cancel"))
            return;

        try
        {
            var data = profile.ReadProjects();
            var project = Project(data);
            var sprint = Active(project);
            var id = ProjectOperations.Text(active, "id");
            if (sprint is null || ProjectOperations.Text(sprint, "id") != id)
                return;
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
                task["blocked"] = false;
            }
            profile.SaveProjects(data);
            Refresh();
            (Host as MainPage)?.SyncAlerts();
            status.Text = "Sprint closed.";
        }
        catch (Exception error) { status.Text = error.Message; }
    }
}
