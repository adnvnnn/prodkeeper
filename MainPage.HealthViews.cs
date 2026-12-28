using System.Text.Json.Nodes;
using ProdKeeper.Core;
using static ProdKeeper.WorkspaceStyle;

namespace ProdKeeper;

public partial class MainPage
{
    private View? LiveStatus(JsonObject project, out Button? headerAction)
    {
        var id = Field(project, "id");
        var environments = Records(project, "envs").ToArray();
        headerAction = ActionButton("+ New health check", () => EditHealthCheck(id), "PrimaryButton");
        var data = project.Root;
        var sections = Stack();
        var healthy = 0;
        var failed = 0;
        var cards = environments.Select(endpoint =>
        {
            var checkId = Field(endpoint, "id");
            var target = Field(endpoint, "checkUrl");
            if (target.Length == 0)
                target = Field(endpoint, "url");
            var name = Field(endpoint, "name", target);
            if (target.Length == 0)
                return Section(name, Actions(HealthButtons(id, endpoint)));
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
            actions.AddRange(HealthButtons(id, endpoint));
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
        if (cards.Length > 0)
        {
            sections.Add(totals);
            sections.Add(AdaptiveGrid(cards, 550));
        }
        var history = new VerticalStackLayout { Spacing = 0 };
        foreach (var row in Records(data.AsObject(), "history")
            .Where(row => Field(row, "projectId") == id && Field(row, "kind") == "health").Take(15))
            AddOperationRow(history, row);
        if (history.Children.Count > 0)
            sections.Add(Section("Recent operations", history));
        return sections.Children.Count == 0 ? null : sections;
    }

    private View[] HealthButtons(string projectId, JsonObject endpoint) =>
    [
        ActionButton("Edit", () => EditHealthCheck(projectId, endpoint)),
        ActionButton("Delete", async () =>
        {
            var id = Field(endpoint, "id");
            var name = Field(endpoint, "name", Field(endpoint, "url"));
            if (!await ShowAlertAsync("Delete health check", $"Delete \"{name}\"? The history is kept.", "Delete", "Cancel"))
                return;
            try
            {
                var data = profile.ReadProjects();
                var project = Records(data, "projects").First(p => Field(p, "id") == projectId);
                if (Records(project, "deploys").Any(d => Field(d, "envId") == id))
                {
                    ShowToast("Change the environment in linked deployments before deleting this check.", "warn");
                    return;
                }
                var item = Records(project, "envs").First(e => Field(e, "id") == id);
                project["envs"]!.AsArray().Remove(item);
                profile.SaveProjects(data);
                ShowProjectTab("status");
                SyncAlerts();
                ShowToast("Health check deleted");
            }
            catch (Exception error) { ShowToast(error.Message, "fail"); }
        }, "DangerButton")
    ];

    private void EditHealthCheck(string projectId, JsonObject? endpoint = null)
    {
        string Value(string key) => endpoint is null ? "" : Field(endpoint, key);
        var name = new Entry { Text = Value("name") };
        var site = new Entry { Text = Value("url") };
        var target = new Entry { Text = Value("checkUrl"), Placeholder = "Defaults to site URL" };
        var methods = new[] { "GET", "HEAD", "POST", "PUT", "PATCH", "DELETE", "OPTIONS" };
        var method = new Picker { ItemsSource = methods, SelectedIndex = Value("method").Length == 0
            ? 0 : Array.IndexOf(methods, Value("method").ToUpperInvariant()) };
        var expected = new Entry { Text = Value("expect"), Placeholder = "Any 2xx" };
        var keyword = new Entry { Text = Value("keyword") };
        var headers = new Editor { Text = Value("headers"), Placeholder = "Name: value, one per line",
            AutoSize = EditorAutoSizeOption.TextChanges, MinimumHeightRequest = 65 };
        var error = new Label { Style = Get("DialogMessage") };
        var submit = ActionButton("Save", Save);
        OpenEditor(endpoint is null ? "New health check" : "Edit health check", null,
            WorkspaceStyle.Field(name, "Name"), WorkspaceStyle.Field(site, "Site URL"),
            WorkspaceStyle.Field(target, "Health-check URL"),
            AdaptiveGrid([WorkspaceStyle.Field(method, "HTTP method"), WorkspaceStyle.Field(expected, "Expected HTTP status")], 180),
            WorkspaceStyle.Field(keyword, "Required response text"), WorkspaceStyle.Field(headers, "Request headers"),
            error, EditorFooter(submit));

        void Save()
        {
            error.Text = "";
            var url = site.Text?.Trim() ?? "";
            var checkUrl = target.Text?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(name.Text)) { FieldError(name, "Enter a name."); return; }
            if (url.Length == 0 && checkUrl.Length == 0)
            {
                FieldError(target, "Enter a site URL or health-check URL.");
                return;
            }
            ClearFieldError(target);
            foreach (var input in new[] { site, target })
            {
                if (string.IsNullOrWhiteSpace(input.Text)) continue;
                if (!Uri.TryCreate(input.Text.Trim(), UriKind.Absolute, out var uri) ||
                    uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0)
                {
                    FieldError(input, "Enter an HTTP or HTTPS URL without embedded credentials.");
                    return;
                }
            }
            if (method.SelectedItem is not string verb) { FieldError(method, "Select an HTTP method."); return; }
            if (!string.IsNullOrWhiteSpace(expected.Text) && (!int.TryParse(expected.Text, out var code) || code is < 100 or > 599))
            {
                FieldError(expected, "Enter an HTTP status from 100 to 599.");
                return;
            }
            if ((headers.Text ?? "").Split('\n').Any(line => line.Trim().Length > 0 && line.Trim().IndexOf(':') <= 0))
            {
                FieldError(headers, "Use Name: value for each header.");
                return;
            }
            try
            {
                var data = profile.ReadProjects();
                var project = Records(data, "projects").First(p => Field(p, "id") == projectId);
                var checks = (JsonArray)(project["envs"] ??= new JsonArray());
                var item = endpoint is null ? new JsonObject { ["id"] = Guid.NewGuid().ToString() }
                    : checks.OfType<JsonObject>().First(e => Field(e, "id") == Value("id"));
                item["name"] = name.Text.Trim();
                item["url"] = url;
                item["checkUrl"] = checkUrl;
                item["method"] = verb;
                item["headers"] = headers.Text?.Trim() ?? "";
                item["expect"] = expected.Text?.Trim() ?? "";
                item["keyword"] = keyword.Text?.Trim() ?? "";
                if (endpoint is null) checks.Add(item);
                profile.SaveProjects(data);
                FinishEditor();
                ShowProjectTab("status");
                SyncAlerts();
                ShowToast("Health check saved");
            }
            catch (Exception ex) { error.Text = ex.Message; }
        }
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
        var project = Records(data, "projects").FirstOrDefault(item => Field(item, "id") == projectId);
        if (project is null || !Records(project, "envs").Any(item => Field(item, "id") == checkId && JsonNode.DeepEquals(item, endpoint)))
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
                ["id"] = Guid.NewGuid().ToString(), ["projectId"] = projectId, ["kind"] = "health", ["refId"] = checkId,
                ["title"] = "Health check · " + Field(endpoint, "name", Field(endpoint, "url")), ["start"] = started, ["end"] = finished,
                ["status"] = result?.IsHealthy == true ? "ok" : "fail", ["log"] = result?.ToString() ?? errorMessage
            });
            while (history.Count > 400)
                history.RemoveAt(history.Count - 1);
        }
        profile.SaveProjects(data);
        if (recordHistory && section == "Project" && projectTab == "status" && (Projects.SelectedItem as Choice)?.Id == projectId)
            ShowProjectTab("status");
        if (recordHistory)
            SyncAlerts();
    }
}
