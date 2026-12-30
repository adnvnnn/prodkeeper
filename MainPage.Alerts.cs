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
    private readonly HashSet<string> seenAlerts = [];
    private CancellationTokenSource? toastToken;
    private readonly Dictionary<string, GitAlertStatus> gitAlertStatus = new();
    private long gitAlertCheckedAt;
    private bool gitAlertsRefreshing;
    private CancellationTokenSource? gitAlertToken;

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
        gitAlertToken?.Cancel();
        gitAlertToken?.Dispose();
        gitAlertToken = null;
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
            var alerts = AlertCenter.Build(document, profile.ReadVault(), gitAlertStatus);
            currentAlerts = alerts;
            var critical = alerts.Where(alert => alert.Severity == "bad").ToArray();
            tray?.SetStatus(critical.Length, alerts.Count - critical.Length);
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
            RefreshGitAlerts(first);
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

    // Git status is read in the background; SyncAlerts uses the last known state and rebuilds when it changes.
    internal void RefreshGitAlerts(bool force = false)
    {
        if (!profile.IsUnlocked || gitAlertsRefreshing)
            return;
        var wait = force ? 2000 : 15000;
        if (Environment.TickCount64 - gitAlertCheckedAt < wait)
            return;
        var repos = Records(profile.ReadProjects(), "projects")
            .Select(project => (Id: Field(project, "id"), Path: Field(project, "repoPath")))
            .Where(item => item.Path.Length > 0)
            .ToArray();
        gitAlertsRefreshing = true;
        var token = new CancellationTokenSource();
        gitAlertToken = token;
        _ = Task.Run(async () =>
        {
            var next = new Dictionary<string, GitAlertStatus>();
            foreach (var (id, path) in repos)
            {
                if (token.IsCancellationRequested)
                    break;
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(20));
                    var repo = await GitRepository.Read(path, timeout.Token);
                    next[id] = new(repo.Changes, repo.Ahead, repo.Behind, repo.Branch, "");
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception error)
                {
                    var message = error.Message.Replace('\r', ' ').Replace('\n', ' ').Trim();
                    if (message.Contains("not a git repository", StringComparison.OrdinalIgnoreCase))
                        message = "This folder is not a git repository";
                    else if (error is DirectoryNotFoundException)
                        message = "Repository path not found";
                    next[id] = new(0, 0, 0, "", message.Length > 0 ? message : "Git failed");
                }
            }
            MainThread.BeginInvokeOnMainThread(() =>
            {
                gitAlertsRefreshing = false;
                if (gitAlertToken == token)
                    gitAlertToken = null;
                var cancelled = token.IsCancellationRequested;
                token.Dispose();
                if (cancelled || !profile.IsUnlocked)
                    return;
                var changed = gitAlertStatus.Count != next.Count ||
                    next.Any(item => !gitAlertStatus.TryGetValue(item.Key, out var old) || old != item.Value);
                gitAlertStatus.Clear();
                foreach (var item in next)
                    gitAlertStatus[item.Key] = item.Value;
                gitAlertCheckedAt = Environment.TickCount64;
                alertRevision = -1;
                SyncAlerts(force: true);
                if (changed && AlertMenuLayer.IsVisible)
                    RenderAlertMenu();
            });
        });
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
        if (currentAlerts.Count == 0)
            return;
        RenderAlertMenu();
        AlertMenuLayer.IsVisible = true;
    }

    private void RenderAlertMenu()
    {
        AlertMenuBody.Children.Clear();
        foreach (var alert in currentAlerts)
            AlertMenuBody.Children.Add(AlertRow(alert));
    }

    private void OnAlertMenuDismiss(object? sender, TappedEventArgs e) => CloseAlertMenu();

    private void CloseAlertMenu() => AlertMenuLayer.IsVisible = false;

    private View AlertRow(AlertItem item)
    {
        var row = new Grid
        {
            ColumnDefinitions = [new(GridLength.Auto), new(GridLength.Star)],
            ColumnSpacing = 10, Padding = new Thickness(4, 8)
        };
        var dot = new BoxView
        {
            WidthRequest = 8, HeightRequest = 8, CornerRadius = 4,
            VerticalOptions = LayoutOptions.Start, Margin = new Thickness(0, 5, 0, 0)
        };
        var severity = item.Severity == "bad" ? "bad" : "warn";
        ApplyStatusColor(dot, BoxView.ColorProperty, severity);
        row.Add(dot);
        var text = new Label
        {
            Text = $"{item.ProjectName} — {item.Text}",
            LineBreakMode = LineBreakMode.WordWrap, VerticalOptions = LayoutOptions.Center
        };
        ApplyStatusColor(text, Label.TextColorProperty, severity);
        row.Add(text, 1);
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
                : new Visit("Project", choice.Id, alert.Target, Config: alert.Target == "publish" ? alert.RefId : null);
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
