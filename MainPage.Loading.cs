using System.Diagnostics;
using System.Text.Json.Nodes;
using ProdKeeper.Core;

namespace ProdKeeper;

public partial class MainPage
{
    private CancellationTokenSource? pendingView;
    private int loadingVersion;

    // MAUI controls must be created on the UI thread. Leave time for input and layout
    // between batches, even when individual rows are inexpensive to construct.
    private void RenderRows(Queue<Action> rows, Func<bool> current, Action? completed = null)
    {
        void Next()
        {
            if (!profile.IsUnlocked || !current())
                return;
            try
            {
                var start = Stopwatch.GetTimestamp();
                for (var n = 0; n < 8 && rows.TryDequeue(out var add); n++)
                {
                    add();
                    if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 5)
                        break;
                }
                if (rows.Count == 0)
                    completed?.Invoke();
                else
                    Dispatcher.DispatchDelayed(TimeSpan.FromMilliseconds(16), Next);
            }
            catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
        }
        Next();
    }

    private int BeginLoading()
    {
        var version = ++loadingVersion;
        if (LoadingBar.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.ProgressBar bar)
        {
            bar.IsIndeterminate = true;
            // The compositor can show the bar even while the UI thread builds controls.
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(bar);
            var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
            fade.DelayBehavior = Microsoft.UI.Composition.AnimationDelayBehavior.SetInitialValueBeforeDelay;
            fade.DelayTime = TimeSpan.FromMilliseconds(150);
            fade.Duration = TimeSpan.FromMilliseconds(80);
            fade.InsertKeyFrame(0, 0);
            fade.InsertKeyFrame(1, 1);
            visual.StartAnimation("Opacity", fade);
        }
        return version;
    }

    private void EndLoading(int version)
    {
        if (version != loadingVersion ||
            LoadingBar.Handler?.PlatformView is not Microsoft.UI.Xaml.Controls.ProgressBar bar)
            return;
        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(bar);
        visual.StopAnimation("Opacity");
        visual.Opacity = 0;
        bar.IsIndeterminate = false;
    }

    private void CancelPendingView()
    {
        if (pendingView != null)
            EndLoading(loadingVersion);
        pendingView?.Cancel();
        pendingView = null;
    }

    // Only user-initiated reads go through this path. Never cancel a save or a running command.
    private void LoadView(string name, Action<JsonObject> present) =>
        RunView(name, async token =>
        {
            var data = await profile.ReadProjectsAsync(token);
            return () => present(data);
        });

    internal void LoadTab(string name, Action<JsonObject> present) =>
        LoadView(name, present);

    internal void LoadTab(string name, Action present) =>
        RunView(name, _ => Task.FromResult(present));

    private Task WaitForLayout()
    {
        if (LoadingBar.Handler?.PlatformView is not Microsoft.UI.Xaml.UIElement bar)
            return Task.CompletedTask;
        var ready = new TaskCompletionSource();
        return bar.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => ready.SetResult())
            ? ready.Task : Task.CompletedTask;
    }

    private async void RunView(string name, Func<CancellationToken, Task<Action>> prepare)
    {
        CancelPendingView();
        using var request = new CancellationTokenSource();
        pendingView = request;
        var version = BeginLoading();
        var timer = Stopwatch.StartNew();
        try
        {
            while (profile.IsUnlocked && !request.IsCancellationRequested)
            {
                var revision = profile.Revision;
                var present = await prepare(request.Token);
                // Give WinUI a chance to commit the loading animation before a long layout.
                if (!request.IsCancellationRequested)
                    await WaitForLayout();
                if (request.IsCancellationRequested || !profile.IsUnlocked)
                    return;
                if (revision != profile.Revision)
                    continue;

                pendingView = null;
                var read = timer.ElapsedMilliseconds;
                present();
                // Keep the indicator through the first layout of the new tab.
                await WaitForLayout();
                Debug.WriteLine($"[View] {name} read {read} ms, build {timer.ElapsedMilliseconds - read} ms");
                break;
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!request.IsCancellationRequested && profile.IsUnlocked)
                System.Diagnostics.Debug.WriteLine(error);
        }
        finally
        {
            EndLoading(version);
            if (pendingView == request)
                pendingView = null;
        }
    }

    internal void LoadReport(string? project, DateTime first, DateTime last,
        Action<JsonObject, ActivityReport.Report> present) =>
        RunView("Reports", async token =>
        {
            var data = await profile.ReadProjectsAsync(token);
            var report = await Task.Run(() => ActivityReport.Build(data, project, first, last), token);
            return () => present(data, report);
        });

    private void NavigateToSection(string destination)
    {
        CancelPendingView();
        if (destination == section)
            return;
        var ready = destination switch
        {
            "Projects" => true,
            "Settings" => settingsRevision == profile.Revision,
            "History" => historyRevision == profile.Revision,
            "Reports" => reports != null && reportKey == (profile.Revision, DateTime.Today),
            "Tasks" => taskKey == CurrentTaskKey(false),
            _ => false
        };
        if (ready)
            ShowSection(destination);
        else if (destination == "Reports")
            LoadReport(null, DateTime.Today.AddDays(-29), DateTime.Today,
                (data, report) => ShowSection(destination, data: data, report: report));
        else
            LoadView(destination, data => ShowSection(destination, data: data));
    }
}
