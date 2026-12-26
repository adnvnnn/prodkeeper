using System.Globalization;
using System.Text.Json.Nodes;
using ProdKeeper.Core;
using static ProdKeeper.WorkspaceStyle;

namespace ProdKeeper;

public partial class MainPage
{
    private TrayService? tray;
    private IDispatcherTimer? healthTimer;
    private bool healthChecking;
    private bool alertsInitialized;
    private IReadOnlyList<AlertItem> currentAlerts = [];
    private IReadOnlyList<AlertItem> dismissedAlerts = [];
    private readonly HashSet<string> seenAlerts = [];
    private CancellationTokenSource? toastToken;

    private void InitializeNotifications()
    {
        try
        {
            tray = new TrayService(
                () => MainThread.BeginInvokeOnMainThread(ActivateWindow),
                () => MainThread.BeginInvokeOnMainThread(() => OnLock(null, EventArgs.Empty)),
                () => MainThread.BeginInvokeOnMainThread(() => Application.Current?.Quit()));
        }
        catch { tray = null; }
    }

    internal void Shutdown()
    {
        CancelPendingView();
        StopHealthTimer();
        ProjectOperationsPage.OperationCompleted -= OnOperationCompleted;
        toastToken?.Cancel();
        toastToken?.Dispose();
        toastToken = null;
        tray?.Dispose();
        tray = null;
    }

    private void ActivateWindow()
    {
        if (Window?.Handler?.PlatformView is Microsoft.UI.Xaml.Window window)
            TrayService.Activate(WinRT.Interop.WindowNative.GetWindowHandle(window));
        else if (Application.Current?.Windows.FirstOrDefault()?.Handler?.PlatformView is Microsoft.UI.Xaml.Window other)
            TrayService.Activate(WinRT.Interop.WindowNative.GetWindowHandle(other));
    }

    private long alertRevision = -1;
    private long lastAlertCheck;

    internal void SyncAlerts(bool first = false, bool force = false)
    {
        if (!profile.IsUnlocked)
            return;
        // Reuse only the alert results, never the decrypted documents.
        if (!first && !force && alertRevision == profile.Revision && Environment.TickCount64 - lastAlertCheck < 30000)
            return;
        try
        {
            var document = profile.ReadProjects();
            var built = AlertCenter.Build(document, profile.ReadVault());
            var dismissed = ReadDismissedAlerts(document);
            var present = built.Select(AlertKey).ToHashSet();
            if (dismissed.RemoveWhere(key => !present.Contains(key)) > 0)
                SaveDismissedAlerts(document, dismissed);
            dismissedAlerts = built.Where(alert => dismissed.Contains(AlertKey(alert))).ToArray();
            var alerts = built.Where(alert => !dismissed.Contains(AlertKey(alert))).ToArray();
            currentAlerts = alerts;
            var critical = alerts.Where(alert => alert.Severity == "bad").ToArray();
            tray?.SetStatus(critical.Length, alerts.Length - critical.Length);
            UpdateAlertsButton();

            var keys = critical.Select(AlertKey).ToHashSet();
            var fresh = critical.Where(alert => !seenAlerts.Contains(AlertKey(alert))).ToArray();
            seenAlerts.RemoveWhere(key => !keys.Contains(key));
            foreach (var key in keys)
                seenAlerts.Add(key);
            alertRevision = profile.Revision;
            lastAlertCheck = Environment.TickCount64;
            var isFirst = first || !alertsInitialized;
            alertsInitialized = true;
            if (fresh.Length == 0)
                return;
            var settings = document["settings"] as JsonObject;
            if ((bool?)settings?["notifyOn"] == false)
                return;
            var today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (isFirst && (string?)settings?["notified"] == today)
                return;
            if (isFirst)
            {
                settings ??= (JsonObject)(document["settings"] = new JsonObject());
                settings["notified"] = today;
                profile.SaveProjects(document);
            }
            var title = fresh.Length > 1 ? $"{fresh.Length} critical alerts" : "Critical alert";
            var body = fresh.Length > 1
                ? string.Join("\n", fresh.Take(3).Select(alert => $"{alert.ProjectName}: {alert.Text}"))
                : $"{fresh[0].ProjectName} — {fresh[0].Text}";
            tray?.Notify(title, body, critical: true);
        }
        catch
        {
            alertsInitialized = true;
        }
    }

    private static string AlertKey(AlertItem alert) => $"{alert.ProjectId}|{alert.Text}";

    private static HashSet<string> ReadDismissedAlerts(JsonObject document) =>
        ((document["settings"]?["dismissedAlerts"] as JsonArray ?? []).OfType<JsonValue>()
            .Select(value => (string?)value)
            .Where(value => value is not null)
            .Select(value => value!)).ToHashSet();

    private void SaveDismissedAlerts(JsonObject document, HashSet<string> keys)
    {
        var settings = (JsonObject)(document["settings"] ??= new JsonObject());
        settings["dismissedAlerts"] = new JsonArray(keys.Select(key => (JsonNode)JsonValue.Create(key)!).ToArray());
        profile.SaveProjects(document);
    }

    private void DismissAlert(AlertItem alert)
    {
        if (!profile.IsUnlocked)
            return;
        try
        {
            var document = profile.ReadProjects();
            var keys = ReadDismissedAlerts(document);
            keys.Add(AlertKey(alert));
            SaveDismissedAlerts(document, keys);
            SyncAlerts();
            RefreshAlertMenu();
        }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
    }

    private void RestoreAlert(AlertItem alert)
    {
        if (!profile.IsUnlocked)
            return;
        try
        {
            var document = profile.ReadProjects();
            var keys = ReadDismissedAlerts(document);
            keys.Remove(AlertKey(alert));
            SaveDismissedAlerts(document, keys);
            SyncAlerts();
            RefreshAlertMenu();
        }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
    }

    private void UpdateAlertsButton()
    {
        var count = currentAlerts.Count;
        var critical = currentAlerts.Any(alert => alert.Severity == "bad");
        AlertBadge.IsVisible = count > 0;
        ApplyStatusColor(AlertBadge, VisualElement.BackgroundColorProperty, critical ? "bad" : "warn");
        AlertCount.Text = count > 99 ? "99+" : count.ToString();
        SemanticProperties.SetDescription(AlertsButton, count == 0 ? "Alerts" : $"{count} alerts");
        if (count == 0)
        {
            ToolTipProperties.SetText(AlertsButton, "Alerts");
        }
        else
        {
            ToolTipProperties.SetText(AlertsButton, critical
                ? $"{count} alerts, {currentAlerts.Count(alert => alert.Severity == "bad")} critical"
                : $"{count} warnings");
        }
    }

    private void OnAlertsClicked(object? sender, EventArgs e)
    {
        if (!profile.IsUnlocked)
            return;
        if (AlertMenuLayer.IsVisible)
        {
            CloseAlertMenu();
            return;
        }
        SyncAlerts(force: true);
        if (currentAlerts.Count == 0 && dismissedAlerts.Count == 0)
            return;
        RefreshAlertMenu(sync: false);
    }

    private void OnAlertMenuDismiss(object? sender, TappedEventArgs e) => CloseAlertMenu();

    private void CloseAlertMenu() => AlertMenuLayer.IsVisible = false;

    private void RefreshAlertMenu(bool sync = true)
    {
        if (!profile.IsUnlocked)
            return;
        if (sync)
            SyncAlerts(force: true);
        AlertMenuBody.Children.Clear();
        foreach (var alert in currentAlerts)
            AlertMenuBody.Children.Add(AlertRow(alert, dismissed: false));
        if (dismissedAlerts.Count > 0)
        {
            if (AlertMenuBody.Children.Count > 0)
                AlertMenuBody.Children.Add(Divider());
            var heading = Caption("Dismissed");
            heading.FontAttributes = FontAttributes.Bold;
            AlertMenuBody.Children.Add(heading);
            foreach (var alert in dismissedAlerts)
                AlertMenuBody.Children.Add(AlertRow(alert, dismissed: true));
        }
        if (AlertMenuBody.Children.Count == 0)
        {
            CloseAlertMenu();
            return;
        }
        AlertMenuLayer.IsVisible = true;
    }

    private View AlertRow(AlertItem item, bool dismissed)
    {
        var row = new Grid
        {
            ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star), new(GridLength.Auto)],
            ColumnSpacing = 10, Padding = new Thickness(4, 8)
        };
        var dot = new BoxView
        {
            WidthRequest = 8, HeightRequest = 8, CornerRadius = 4,
            VerticalOptions = LayoutOptions.Start, Margin = new Thickness(0, 5, 0, 0)
        };
        var severity = item.Severity == "bad" ? "bad" : "warn";
        ApplyStatusColor(dot, BoxView.ColorProperty, severity);
        if (dismissed)
            dot.Opacity = 0.35;
        row.Add(dot);
        var text = new Label
        {
            Text = $"{item.ProjectName} — {item.Text}",
            LineBreakMode = LineBreakMode.WordWrap, VerticalOptions = LayoutOptions.Center
        };
        ApplyStatusColor(text, Label.TextColorProperty, severity);
        if (dismissed)
            text.Opacity = 0.65;
        row.Add(text, 1);
        var action = dismissed
            ? ActionButton("Restore", () => RestoreAlert(item), "NavButton")
            : ActionButton("Dismiss", () => DismissAlert(item), "NavButton");
        ToolTipProperties.SetText(action, dismissed ? "Show this alert again" : "Move this alert to Dismissed");
        row.Add(action, 2);
        var tap = new TapGestureRecognizer();
        tap.Tapped += (_, _) => OpenAlert(item);
        row.GestureRecognizers.Add(tap);
        return row;
    }

    private void OpenAlert(AlertItem alert)
    {
        CloseAlertMenu();
        if (alert.ProjectId.Length > 0 && Projects.ItemsSource is List<Choice> choices &&
            choices.Find(choice => choice.Id == alert.ProjectId) is { } choice)
        {
            Projects.SelectedItem = choice;
            taskList = false;
            var visit = alert.Target == "db" && alert.RefId.Length > 0
                ? new Visit("Project", choice.Id, "db", "dbupdate", alert.RefId)
                : new Visit("Project", choice.Id, alert.Target);
            ShowSection("Project", visit);
            return;
        }
        ShowSection(alert.Target switch { "Tasks" => "Tasks", "Projects" => "Projects", _ => "Vault" });
    }

    private void OnOperationCompleted(string projectId, string title, string status)
    {
        var label = status == "ok" ? "success" : status is "cancel" or "killed" ? "stopped" : "failed";
        ShowToast($"{title}: {label}", status);
        SyncAlerts();
    }

    internal void ShowToast(string message, string status = "ok")
    {
        if (!profile.IsUnlocked)
            return;
        ToastLabel.Text = message;
        ApplyStatusColor(ToastLabel, Label.TextColorProperty, status);
        Toast.IsVisible = true;
        toastToken?.Cancel();
        toastToken?.Dispose();
        var token = new CancellationTokenSource();
        toastToken = token;
        _ = Task.Delay(status == "fail" ? 4500 : 2200, token.Token).ContinueWith(task =>
        {
            if (!task.IsCanceled)
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (toastToken == token)
                        Toast.IsVisible = false;
                });
        }, TaskScheduler.Default);
    }

    private void RestartHealthTimer()
    {
        StopHealthTimer();
        if (!profile.IsUnlocked)
            return;
        var minutes = (int?)profile.ReadProjects()["settings"]?["healthMin"] ?? 5;
        if (minutes <= 0)
            return;
        healthTimer = Dispatcher.CreateTimer();
        healthTimer.Interval = TimeSpan.FromMinutes(minutes);
        healthTimer.Tick += async (_, _) => await RunBackgroundHealthChecksAsync();
        healthTimer.Start();
    }

    private void StopHealthTimer()
    {
        healthTimer?.Stop();
        healthTimer = null;
    }

    private async Task RunBackgroundHealthChecksAsync()
    {
        if (healthChecking || !profile.IsUnlocked)
            return;
        healthChecking = true;
        try
        {
            foreach (var project in Records(profile.ReadProjects(), "projects").ToArray())
            {
                if (!profile.IsUnlocked)
                    return;
                var projectId = Field(project, "id");
                var endpoints = Records(project, "envs")
                    .Where(item => Field(item, "url").Length > 0 || Field(item, "checkUrl").Length > 0).ToArray();
                foreach (var endpoint in endpoints)
                {
                    if (!profile.IsUnlocked)
                        return;
                    try { await CheckWebsite(projectId, endpoint, recordHistory: false); }
                    catch { }
                }
            }
            if (!profile.IsUnlocked)
                return;
            SyncAlerts();
            if (section == "Project" && projectTab == "status")
                ShowProjectTab("status");
            else if (section == "Project" && projectTab == "overview" && Projects.SelectedItem is Choice current)
                SetSectionContent(ProjectDashboard(current.Id));
        }
        finally
        {
            healthChecking = false;
        }
    }
}
