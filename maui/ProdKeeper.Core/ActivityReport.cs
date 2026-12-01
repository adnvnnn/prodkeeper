using System.Text;
using System.Text.Json.Nodes;

namespace ProdKeeper.Core;

public static class ActivityReport
{
    public static string Summarize(JsonObject data, string? projectId, DateTime first, DateTime last)
    {
        if (last.Date < first.Date)
            throw new ArgumentException("The end date must be on or after the start date.");
        var days = (last.Date - first.Date).Days + 1;
        var start = LocalMilliseconds(first.Date);
        var end = LocalMilliseconds(last.Date.AddDays(1));
        var previous = LocalMilliseconds(first.Date.AddDays(-days));

        var projects = Items(data, "projects")
            .Where(item => projectId is null || ProjectOperations.Text(item, "id") == projectId).ToArray();
        var ids = projects.Select(item => ProjectOperations.Text(item, "id")).ToHashSet();
        var tasks = projects.SelectMany(project => Items(project, "tasks"))
            .Concat(Items(data, "archive").Where(item => ids.Contains(ProjectOperations.Text(item, "pid")))
                .Select(item => item["t"]).OfType<JsonObject>()).ToArray();
        var runs = Items(data, "runlog").Where(item => ids.Contains(ProjectOperations.Text(item, "pid"))).ToArray();
        var known = runs.Select(item => ProjectOperations.Text(item, "id")).ToHashSet();
        var legacyRuns = Items(data, "history")
            .Where(item => ids.Contains(ProjectOperations.Text(item, "projectId")) &&
                !known.Contains(ProjectOperations.Text(item, "id")) && ProjectOperations.Text(item, "status") != "running")
            .Select(item => new JsonObject
            {
                ["t"] = Timestamp(item, "start"),
                ["k"] = ProjectOperations.Text(item, "kind"),
                ["s"] = ProjectOperations.Text(item, "status")
            });
        runs = runs.Concat(legacyRuns).ToArray();
        var checks = projects.SelectMany(project => Items(project, "envs"))
            .SelectMany(endpoint => (data["checks"]?[ProjectOperations.Text(endpoint, "id")] as JsonArray ?? []).OfType<JsonObject>())
            .ToArray();

        int CountWindow(IEnumerable<JsonObject> items, string key, long lower, long upper) =>
            items.Count(item => Timestamp(item, key) is var ts && ts >= lower && ts < upper);
        string Compare(int current, int prior) => $"{current} (previous period {prior})";

        var text = new StringBuilder();
        text.AppendLine($"{first:d} to {last:d}");
        text.AppendLine();
        text.AppendLine($"Tasks created: {Compare(CountWindow(tasks, "createdAt", start, end), CountWindow(tasks, "createdAt", previous, start))}");
        text.AppendLine($"Tasks completed: {Compare(CountWindow(tasks, "doneAt", start, end), CountWindow(tasks, "doneAt", previous, start))}");
        foreach (var (kind, label) in new[] { ("deploy", "Deploys"), ("backup", "Backups"), ("dbupdate", "Database updates"), ("publish", "Publishes") })
        {
            var related = runs.Where(item => ProjectOperations.Text(item, "k") == kind).ToArray();
            var successes = related.Where(item => ProjectOperations.Text(item, "s") == "ok").ToArray();
            var total = CountWindow(related, "t", start, end);
            var successful = CountWindow(successes, "t", start, end);
            var rate = total == 0 ? "" : $" · {successful * 100d / total:F1}% succeeded";
            text.AppendLine($"{label}: {Compare(total, CountWindow(related, "t", previous, start))}{rate}");
        }
        var healthCount = CountWindow(checks, "t", start, end);
        if (healthCount > 0)
        {
            var healthy = CountWindow(checks.Where(item => (bool?)item["ok"] == true), "t", start, end);
            text.AppendLine($"Recorded healthy checks: {healthy}/{healthCount} ({healthy * 100d / healthCount:F1}%)");
        }

        var closed = projects.SelectMany(project => Items(project, "sprints")).ToArray();
        text.AppendLine($"Sprints closed: {Compare(CountWindow(closed, "closedAt", start, end), CountWindow(closed, "closedAt", previous, start))}");
        text.AppendLine();
        text.AppendLine("Completed tasks");
        foreach (var task in tasks.Where(item => Timestamp(item, "doneAt") >= start && Timestamp(item, "doneAt") < end)
                     .OrderByDescending(item => Timestamp(item, "doneAt")))
            text.AppendLine(ProjectOperations.Text(task, "title"));
        return text.ToString().TrimEnd();
    }

    private static long LocalMilliseconds(DateTime date) =>
        new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Local)).ToUnixTimeMilliseconds();

    private static long Timestamp(JsonObject item, string key) =>
        long.TryParse(ProjectOperations.Text(item, key), out var value) ? value : 0;

    private static IEnumerable<JsonObject> Items(JsonObject data, string field) =>
        (data[field] as JsonArray ?? []).OfType<JsonObject>();
}
