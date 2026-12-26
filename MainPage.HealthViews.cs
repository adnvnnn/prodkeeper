using System.Text.Json.Nodes;
using ProdKeeper.Core;
using static ProdKeeper.WorkspaceStyle;

namespace ProdKeeper;

public partial class MainPage
{
    private View LiveStatus(JsonObject project)
    {
        var id = Field(project, "id");
        var environments = Records(project, "envs")
            .Where(item => Field(item, "url").Length != 0 || Field(item, "checkUrl").Length != 0).ToArray();
        if (environments.Length == 0)
            return Section("No monitoring URL defined", Caption("Configure website URLs and health checks in Operations."),
                Actions(ActionButton("Open Operations", () => ShowProjectTab("settings", "health"), "PrimaryButton")));

        var data = project.Root;
        var healthy = 0;
        var failed = 0;
        var cards = environments.Select(endpoint =>
        {
            var checkId = Field(endpoint, "id");
            var target = Field(endpoint, "checkUrl");
            if (target.Length == 0)
                target = Field(endpoint, "url");
            var name = Field(endpoint, "name", target);
            var samples = (data["checks"]?[checkId] as JsonArray ?? []).OfType<JsonObject>().ToArray();
            var result = samples.LastOrDefault();
            var isHealthy = (bool?)result?["ok"] == true;
            if (isHealthy) healthy++;
            else if (result is not null) failed++;
            var lastCheck = result is not null && long.TryParse(Field(result, "t"), out var last) && last is > 0 and <= 253402300799999
                ? DateTimeOffset.FromUnixTimeMilliseconds(last).ToLocalTime().ToString("g") : "";
            var metrics = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star), new(GridLength.Star)], ColumnSpacing = 10 };
            View Metric(string label, string value) =>
                new VerticalStackLayout { Spacing = 3, Children = { Caption(label), new Label { Text = value, FontAttributes = FontAttributes.Bold } } };
            var statusCode = result is null ? "" : Field(result, "s");
            metrics.Add(Metric("Status code", statusCode is "" or "0" ? "—" : $"HTTP {statusCode}"));
            metrics.Add(Metric("Response time", result is null ? "—" : $"{Field(result, "ms", "0")} ms"), 1);
            metrics.Add(Metric($"Uptime ({samples.Length} checks)", samples.Length == 0 ? "—" :
                $"{100d * samples.Count(item => (bool?)item["ok"] == true) / samples.Length:F1}%"), 2);
            var track = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, IsVisible = samples.Length > 0 };
            foreach (var sample in samples.TakeLast(36))
            {
                var ok = (bool?)sample["ok"] == true;
                var status = ok ? "Healthy" : "Check failed";
                var detail = Field(sample, "error", Field(sample, "s") is "" or "0" ? status : $"HTTP {Field(sample, "s")}");
                var stamp = long.TryParse(Field(sample, "t"), out var time) && time is >= 0 and <= 253402300799999
                    ? DateTimeOffset.FromUnixTimeMilliseconds(time).ToLocalTime().ToString("g") : "";
                var bar = ActionButton("", () => ShowDialog(name, ResultLabel(ok ? "ok" : "fail", status), Caption(stamp), new Label { Text = detail },
                    Actions(ActionButton("Close", CloseDialog))), "TaskCheck");
                bar.WidthRequest = 11;
                bar.Margin = new Thickness(0, 0, 3, 4);
                bar.BorderWidth = 0;
                ApplyStatusColor(bar, Button.BackgroundColorProperty, ok ? "ok" : "fail");
                SemanticProperties.SetDescription(bar, $"{status}, {stamp}");
                ToolTipProperties.SetText(bar, $"{stamp} · {status} · {detail}");
                track.Children.Add(bar);
            }
            var check = new Button { Text = "Check now", Style = Get("PrimaryButton") };
            check.Clicked += async (_, _) =>
            {
                check.IsEnabled = false;
                check.Text = "Checking…";
                try { await CheckWebsite(id, endpoint); }
                catch (Exception error) { ShowToast(error.Message, "fail"); }
                finally { check.Text = "Check now"; check.IsEnabled = true; }
            };
            var actions = new List<View> { check };
            if (Uri.TryCreate(Field(endpoint, "url"), UriKind.Absolute, out var address) &&
                address.Scheme is "http" or "https" && address.UserInfo.Length == 0)
                actions.Add(ActionButton("Open site", async () =>
                {
                    try { await Launcher.Default.OpenAsync(address); }
                    catch (Exception error) { ShowToast(error.Message, "fail"); }
                }));
            var statusText = result is null ? "Not checked" : isHealthy ? "Healthy" : "Check failed";
            var summary = ResultLabel(result is null ? "cancel" : isHealthy ? "ok" : "fail",
                lastCheck.Length == 0 ? statusText : $"{statusText} · Last checked {lastCheck}");
            var url = Caption(target);
            url.IsVisible = name != target;
            url.LineBreakMode = LineBreakMode.CharacterWrap;
            return Section(name, summary, url, Divider(), metrics, track, Actions(actions.ToArray()));
        }).ToArray();
        var totals = Actions(ResultLabel("ok", $"{healthy} healthy"), ResultLabel("fail", $"{failed} failed"),
            ResultLabel("cancel", $"{cards.Length - healthy - failed} unchecked"));
        return Stack(Toolbar(totals, ActionButton("Configure checks", () => ShowProjectTab("settings", "health"))),
            AdaptiveGrid(cards, 550));
    }

    private async Task CheckWebsite(string projectId, JsonObject endpoint, bool recordHistory = true)
    {
        var checkId = Field(endpoint, "id");
        var started = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        HealthResult? result = null;
        var errorMessage = "";
        try { result = await ProjectOperations.CheckAsync(endpoint, profile.ReadVault(), projectId, default); }
        catch (Exception error) { errorMessage = error.Message; }
        if (!profile.IsUnlocked)
            return;

        var data = profile.ReadProjects();
        if (!Records(data, "projects").Any(project => Field(project, "id") == projectId))
            return;
        var checks = (JsonObject)(data["checks"] ??= new JsonObject());
        var samples = (JsonArray)(checks[checkId] ??= new JsonArray());
        var finished = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        samples.Add(new JsonObject
        {
            ["t"] = finished, ["ok"] = result?.IsHealthy ?? false, ["ms"] = result?.ElapsedMilliseconds ?? 0,
            ["s"] = result?.StatusCode ?? 0, ["error"] = errorMessage
        });
        while (samples.Count > 120)
            samples.RemoveAt(0);
        if (recordHistory)
        {
            var history = (JsonArray)(data["history"] ??= new JsonArray());
            history.Insert(0, new JsonObject
            {
                ["id"] = Guid.NewGuid().ToString(), ["projectId"] = projectId, ["kind"] = "health",
                ["title"] = "Health check · " + Field(endpoint, "name", Field(endpoint, "url")), ["start"] = started, ["end"] = finished,
                ["status"] = result?.IsHealthy == true ? "ok" : "fail", ["log"] = result?.ToString() ?? errorMessage
            });
            while (history.Count > 400)
                history.RemoveAt(history.Count - 1);
        }
        profile.SaveProjects(data);
        if (section == "Project" && projectTab == "status" && (Projects.SelectedItem as Choice)?.Id == projectId)
            ShowProjectTab("status");
        if (recordHistory)
            SyncAlerts();
    }
}
