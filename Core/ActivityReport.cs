using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace ProdKeeper.Core;

public static class ActivityReport
{
    public sealed record Metric(string Label, int Current, int Previous, string Detail = "");

    public sealed record Bucket(
        string Label,
        string Title,
        int Created,
        int Completed,
        int Open,
        int Deploys,
        int Backups,
        int DatabaseUpdates,
        int Publishes);

    public sealed record Report(
        string Summary,
        IReadOnlyList<Metric> Metrics,
        IReadOnlyList<string> Completed,
        IReadOnlyList<Bucket> Buckets);

    public static string Summarize(JsonObject data, string? projectId, DateTime first, DateTime last) =>
        Build(data, projectId, first, last).Summary;

    public static Report Build(JsonObject data, string? projectId, DateTime first, DateTime last)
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
        Metric Total(IEnumerable<JsonObject> items, string key, string label) =>
            new(label, CountWindow(items, key, start, end), CountWindow(items, key, previous, start));
        var metrics = new List<Metric>
        {
            Total(tasks, "doneAt", "Tasks completed"),
            Total(tasks, "createdAt", "Tasks created")
        };

        var text = new StringBuilder();
        text.AppendLine($"{first:d} to {last:d}");
        text.AppendLine();
        foreach (var (kind, label) in new[] { ("deploy", "Deploys"), ("backup", "Backups"), ("dbupdate", "Database updates"), ("publish", "Publishes") })
        {
            var related = runs.Where(item => ProjectOperations.Text(item, "k") == kind).ToArray();
            var successes = related.Where(item => ProjectOperations.Text(item, "s") == "ok").ToArray();
            var total = CountWindow(related, "t", start, end);
            var successful = CountWindow(successes, "t", start, end);
            var rate = total == 0 ? "" : $"{successful * 100d / total:F1}% succeeded";
            metrics.Add(new Metric(label, total, CountWindow(related, "t", previous, start), rate));
        }
        foreach (var metric in metrics)
            text.AppendLine($"{metric.Label}: {metric.Current} (previous period {metric.Previous})" +
                (metric.Detail.Length == 0 ? "" : $" · {metric.Detail}"));
        var healthCount = CountWindow(checks, "t", start, end);
        if (healthCount > 0)
        {
            var healthy = CountWindow(checks.Where(item => (bool?)item["ok"] == true), "t", start, end);
            text.AppendLine($"Recorded healthy checks: {healthy}/{healthCount} ({healthy * 100d / healthCount:F1}%)");
        }

        var closed = projects.SelectMany(project => Items(project, "sprints")).ToArray();
        var sprints = Total(closed, "closedAt", "Sprints closed");
        metrics.Add(sprints);
        text.AppendLine($"{sprints.Label}: {sprints.Current} (previous period {sprints.Previous})");
        text.AppendLine();
        text.AppendLine("Completed tasks");
        var completed = tasks.Where(item => Timestamp(item, "doneAt") >= start && Timestamp(item, "doneAt") < end)
            .OrderByDescending(item => Timestamp(item, "doneAt"))
            .Select(task => ProjectOperations.Text(task, "title")).ToArray();
        foreach (var title in completed)
            text.AppendLine(title);
        var buckets = BuildBuckets(tasks, runs, first.Date, last.Date);
        return new Report(text.ToString().TrimEnd(), metrics, completed, buckets);
    }

    private static IReadOnlyList<Bucket> BuildBuckets(JsonObject[] tasks, JsonObject[] runs, DateTime first, DateTime last)
    {
        var slices = new List<(long Start, long End, string Label, string Title)>();
        var days = (last - first).Days + 1;
        if (days <= 31)
        {
            for (var day = first; day <= last; day = day.AddDays(1))
                slices.Add((LocalMilliseconds(day), LocalMilliseconds(day.AddDays(1)),
                    day.Day.ToString(CultureInfo.InvariantCulture),
                    day.ToString("ddd, MMM d, yyyy", CultureInfo.InvariantCulture)));
        }
        else if (days <= 140)
        {
            var weekStart = first.AddDays(-(((int)first.DayOfWeek + 6) % 7));
            for (var week = weekStart; week <= last; week = week.AddDays(7))
            {
                var from = week < first ? first : week;
                var to = week.AddDays(6) > last ? last : week.AddDays(6);
                slices.Add((LocalMilliseconds(from), LocalMilliseconds(to.AddDays(1)),
                    from.ToString("MMM d", CultureInfo.InvariantCulture),
                    $"{from.ToString("MMM d", CultureInfo.InvariantCulture)} – {to.ToString("MMM d", CultureInfo.InvariantCulture)}"));
            }
        }
        else
        {
            var multiYear = first.Year != last.Year;
            for (var month = new DateTime(first.Year, first.Month, 1); month <= last; month = month.AddMonths(1))
            {
                var from = month < first ? first : month;
                var monthEnd = new DateTime(month.Year, month.Month, DateTime.DaysInMonth(month.Year, month.Month));
                var to = monthEnd > last ? last : monthEnd;
                slices.Add((LocalMilliseconds(from), LocalMilliseconds(to.AddDays(1)),
                    from.ToString(multiYear ? "MMM yy" : "MMM", CultureInfo.InvariantCulture),
                    from.ToString("MMMM yyyy", CultureInfo.InvariantCulture)));
            }
        }

        var result = new List<Bucket>();
        foreach (var slice in slices)
        {
            var within = (long ts) => ts >= slice.Start && ts < slice.End;
            int TaskCount(string key) => tasks.Count(task => within(Timestamp(task, key)));
            int RunCount(string kind) => runs.Count(run => ProjectOperations.Text(run, "k") == kind && within(Timestamp(run, "t")));
            var open = tasks.Count(task =>
            {
                var created = Timestamp(task, "createdAt");
                var done = Timestamp(task, "doneAt");
                return created > 0 && created < slice.End && (done == 0 || done >= slice.End);
            });
            result.Add(new Bucket(slice.Label, slice.Title,
                TaskCount("createdAt"), TaskCount("doneAt"), open,
                RunCount("deploy"), RunCount("backup"), RunCount("dbupdate"), RunCount("publish")));
        }
        return result;
    }

    private static long LocalMilliseconds(DateTime date) =>
        new DateTimeOffset(DateTime.SpecifyKind(date, DateTimeKind.Local)).ToUnixTimeMilliseconds();

    private static long Timestamp(JsonObject item, string key) =>
        long.TryParse(ProjectOperations.Text(item, key), out var value) ? value : 0;

    private static IEnumerable<JsonObject> Items(JsonObject data, string field) =>
        (data[field] as JsonArray ?? []).OfType<JsonObject>();
}
