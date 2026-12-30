using System.Globalization;
using System.Text.Json.Nodes;

namespace ProdKeeper.Core;

public sealed record AlertItem(string ProjectId, string ProjectName, string Severity, string Text, string Target, string RefId = "");

public sealed record GitAlertStatus(int Changes, int Ahead, int Behind, string Branch, string Error);

public static class AlertCenter
{
    public static IReadOnlyList<AlertItem> Build(JsonObject data, JsonObject vault,
        IReadOnlyDictionary<string, GitAlertStatus>? git = null)
    {
        var alerts = new List<AlertItem>();
        var settings = data["settings"] as JsonObject;
        var projects = Items(data, "projects").ToArray();
        var history = Items(data, "history").ToArray();
        var checks = data["checks"] as JsonObject;
        var databases = Items(vault, "entries")
            .Where(entry => ProjectOperations.Text(entry, "kind") == "db" && ProjectOperations.Text(entry, "secret").Length > 0)
            .Select(entry => ProjectOperations.Text(entry, "id"))
            .ToHashSet();

        var wip = (int?)settings?["wip"] ?? 3;
        var doing = projects.SelectMany(project => Items(project, "tasks"))
            .Count(task => ProjectOperations.Text(task, "status") == "doing");
        if (wip > 0 && doing > wip)
            alerts.Add(new("", "Tasks", "warn",
                $"{doing} tasks in progress across all projects (WIP limit {wip})", "Tasks"));

        var activeSprints = projects.SelectMany(project => Items(project, "sprints")
            .Where(sprint => sprint["closedAt"] is null)
            .Select(sprint => (Project: project, Sprint: sprint))).ToArray();
        var sprintLimit = (int?)settings?["sprints"] ?? 1;
        if (sprintLimit > 0 && activeSprints.Length > sprintLimit)
            alerts.Add(new("", "Tasks", "warn",
                $"{activeSprints.Length} sprints are running at once ({string.Join(", ", activeSprints.Select(item => ProjectOperations.Text(item.Project, "name")))}; limit {sprintLimit})", "Projects"));

        foreach (var project in projects)
        {
            var projectId = ProjectOperations.Text(project, "id");
            var projectName = ProjectOperations.Text(project, "name", "Project");
            void Add(string severity, string text, string target) => alerts.Add(new(projectId, projectName, severity, text, target));

            if (git is not null && ProjectOperations.Text(project, "repoPath").Length > 0 &&
                git.TryGetValue(projectId, out var repo))
            {
                if (repo.Error.Length > 0)
                    Add("warn", "git repository: " + repo.Error, "git");
                else
                {
                    if (repo.Changes > 0)
                        Add("warn", $"{repo.Changes} changed files not committed", "git");
                    if (repo.Ahead > 0)
                        Add("warn", $"{repo.Ahead} unpushed commits on {repo.Branch}", "git");
                    if (repo.Behind > 0)
                        Add("warn", $"{repo.Behind} new commits on the remote (pull needed)", "git");
                }
            }

            foreach (var (_, sprint) in activeSprints.Where(item => ProjectOperations.Text(item.Project, "id") == projectId))
            {
                var endText = ProjectOperations.Text(sprint, "end");
                if (!DateTime.TryParseExact(endText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end) ||
                    end.Date >= DateTime.Today)
                    continue;
                var days = (DateTime.Today - end.Date).Days;
                Add("warn", $"Sprint \"{ProjectOperations.Text(sprint, "name")}\" ended {days} day{(days == 1 ? "" : "s")} ago — close the sprint", "tasks");
            }

            JsonObject? LastRun(string kind, string refId) => history.FirstOrDefault(entry =>
                ProjectOperations.Text(entry, "projectId") == projectId &&
                ProjectOperations.Text(entry, "kind") == kind &&
                ProjectOperations.Text(entry, "refId") == refId &&
                ProjectOperations.Text(entry, "status") != "running");

            foreach (var deploy in Items(project, "deploys"))
            {
                var run = LastRun("deploy", ProjectOperations.Text(deploy, "id"));
                if (run is not null && ProjectOperations.Text(run, "status") == "fail")
                    Add("bad", $"The last deploy \"{ProjectOperations.Text(deploy, "name")}\" failed", "deploy");
            }
            foreach (var op in Items(project, "ops"))
            {
                if (ProjectOperations.Text(op, "deployId").Length > 0)
                    continue;
                var isDatabase = ProjectOperations.Text(op, "type") == "db";
                var opDatabase = ProjectOperations.Text(op, "dbId");
                if (isDatabase && opDatabase.Length > 0 && !databases.Contains(opDatabase))
                    continue;
                var run = LastRun(isDatabase ? "dbupdate" : "publish", ProjectOperations.Text(op, "id"));
                if (run is not null && ProjectOperations.Text(run, "status") == "fail")
                    alerts.Add(new(projectId, projectName, "bad",
                        $"The last {(isDatabase ? "database update" : "publish")} \"{ProjectOperations.Text(op, "name")}\" failed",
                        isDatabase ? "db" : "publish", ProjectOperations.Text(op, "id")));
            }
            foreach (var backup in Items(project, "backups"))
            {
                var backupId = ProjectOperations.Text(backup, "id");
                var name = ProjectOperations.Text(backup, "name");
                var isDatabaseBackup = ProjectOperations.Text(backup, "type") == "database";
                if (isDatabaseBackup && !databases.Contains(ProjectOperations.Text(backup, "dbId")))
                    continue;
                var target = isDatabaseBackup ? "db" : "backup";
                var run = LastRun("backup", backupId);
                if (run is not null && ProjectOperations.Text(run, "status") == "fail")
                {
                    Add("bad", $"The last backup \"{name}\" failed", target);
                    continue;
                }
                var successful = history.FirstOrDefault(entry =>
                    ProjectOperations.Text(entry, "projectId") == projectId &&
                    ProjectOperations.Text(entry, "kind") == "backup" &&
                    ProjectOperations.Text(entry, "refId") == backupId &&
                    ProjectOperations.Text(entry, "status") == "ok");
                if (successful is null)
                {
                    Add("warn", $"No successful backup of \"{name}\" yet", target);
                    continue;
                }
                var everyHours = (int?)backup["everyHours"] ?? 0;
                var maxAgeHours = everyHours > 0 ? everyHours * 2 : 24 * 7;
                if (long.TryParse(ProjectOperations.Text(successful, "start"), out var started) && started > 0 &&
                    DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - started > maxAgeHours * 3_600_000L)
                    Add("warn", $"Backup \"{name}\" is stale ({Ago(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - started)})", target);
            }
            foreach (var endpoint in Items(project, "envs"))
            {
                var url = ProjectOperations.Text(endpoint, "url");
                var checkUrl = ProjectOperations.Text(endpoint, "checkUrl");
                if (url.Length == 0 && checkUrl.Length == 0)
                    continue;
                var samples = checks?[ProjectOperations.Text(endpoint, "id")] as JsonArray;
                var last = samples?.OfType<JsonObject>().LastOrDefault();
                if (last is null || (bool?)last["ok"] == true)
                    continue;
                var name = ProjectOperations.Text(endpoint, "name");
                var label = name.Length > 0 ? name : url.Length > 0 ? url : checkUrl;
                var error = ProjectOperations.Text(last, "error");
                var code = ProjectOperations.Text(last, "s");
                var detail = error.Length > 0 ? error : code is "" or "0" ? "no response" : $"HTTP {code}";
                Add("bad", $"{label} is unhealthy ({detail})", "status");
            }
        }

        foreach (var entry in Items(vault, "entries"))
        {
            var expires = ProjectOperations.Text(entry, "expires");
            if (expires.Length == 0 || !DateTime.TryParse(expires, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                continue;
            var days = (date.Date - DateTime.Today).Days;
            if (days > 30)
                continue;
            var ownerId = ProjectOperations.Text(entry, "projectId");
            var owner = projects.FirstOrDefault(project => ProjectOperations.Text(project, "id") == ownerId);
            var label = ProjectOperations.Text(entry, "label", "Vault item");
            var text = days < 0 ? $"\"{label}\" has expired" : $"\"{label}\" expires in {days} day{(days == 1 ? "" : "s")}";
            alerts.Add(new(ownerId, owner is null ? "Vault" : ProjectOperations.Text(owner, "name", "Project"),
                days < 0 ? "bad" : "warn", text, "vault"));
        }

        return alerts.OrderBy(alert => alert.Severity == "bad" ? 0 : 1).ToArray();
    }

    private static string Ago(long milliseconds)
    {
        var hours = milliseconds / 3_600_000d;
        if (hours < 24)
            return $"{Math.Max(1, (int)Math.Round(hours))} h ago";
        var days = Math.Max(1, (int)Math.Round(hours / 24));
        return $"{days} day{(days == 1 ? "" : "s")} ago";
    }

    private static IEnumerable<JsonObject> Items(JsonObject data, string field) =>
        (data[field] as JsonArray ?? []).OfType<JsonObject>();
}
