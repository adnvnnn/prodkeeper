using ProdKeeper.Core;

namespace ProdKeeper;

public sealed class GitPage : WorkspaceView
{
    private static readonly string[] Commands =
    [
        "Status", "Branches", "Recent commits", "Tags", "Fetch", "Pull", "Push",
        "Switch branch", "Track remote branch", "Create branch", "Delete merged branch",
        "Merge branch", "Abort merge", "Create tag", "Push tag"
    ];

    private readonly Picker operation = new() { Title = "Git operation", ItemsSource = Commands };
    private readonly Label output = new() { FontFamily = "Consolas" };
    private readonly Button run = new() { Text = "Run" };
    private readonly Button cancel = new() { Text = "Cancel", IsEnabled = false };
    private readonly string directory;
    private CancellationTokenSource? active;

    public GitPage(ContentPage host, string directory) : base(host)
    {
        this.directory = directory;
        operation.SelectedIndex = 0;
        run.Clicked += async (_, _) =>
        {
            if (operation.SelectedItem is not string command)
                return;
            var index = operation.SelectedIndex;
            var name = index >= 7 && index != 12
                ? await PromptAsync(command, index >= 13 ? "Tag name" : "Branch name", "Continue", text => GitStatus.ReferenceError(text.Trim()))
                : "";
            if (!IsLoaded || name is null || (index >= 7 && index != 12 && string.IsNullOrWhiteSpace(name)))
                return;
            await Execute(command, name.Trim(), index >= 5);
        };
        cancel.Clicked += (_, _) => active?.Cancel();
        run.Style = WorkspaceStyle.Get("PrimaryButton");
        Button Quick(string caption, string command, bool confirm = false)
        {
            var button = new Button { Text = caption };
            button.Clicked += async (_, _) => await Execute(command, "", confirm);
            return button;
        }
        var newBranch = new Button { Text = "+ New branch" };
        newBranch.Clicked += async (_, _) =>
        {
            if (active is not null)
                return;
            var name = await PromptAsync("New branch", "Branch name", "Create", text => GitStatus.ReferenceError(text.Trim()));
            if (!string.IsNullOrWhiteSpace(name) && IsLoaded)
                await Execute("Create branch", name.Trim(), false);
        };
        Content = WorkspaceStyle.Stack(
            WorkspaceStyle.Section("Repository", new Label { Text = directory, LineBreakMode = LineBreakMode.CharacterWrap },
                WorkspaceStyle.Actions(Quick("Fetch", "Fetch"), Quick("Pull", "Pull", true), Quick("Push", "Push", true), newBranch),
                WorkspaceStyle.Field(operation), WorkspaceStyle.Actions(run, cancel)),
            WorkspaceStyle.Output(output));
        Loaded += async (_, _) =>
        {
            if (active is null && output.Text is null)
                await Execute("Status", "", false, notify: false);
        };
    }

    internal override void Deactivate()
    {
        active?.Cancel();
    }

    private async Task Execute(string command, string name, bool confirm, bool notify = true)
    {
        void Report(string result, string status)
        {
            if (notify && IsLoaded)
                ((MainPage)Host).ShowToast($"Git · {command}: {result}", status);
        }
        if (active is not null)
            return;
        using var request = new CancellationTokenSource();
        active = request;
        operation.IsEnabled = run.IsEnabled = false;
        cancel.IsEnabled = true;
        try
        {
            if (confirm &&
                !await Host.DisplayAlertAsync(command, $"Run this Git operation in {directory}?", "Continue", "Cancel"))
                return;
            var result = await GitStatus.RunAsync(directory, command, name, request.Token);
            WorkspaceStyle.SetOutput(output, result.Length == 0 ? "Completed." : result);
            Report("success", "ok");
        }
        catch (OperationCanceledException)
        {
            WorkspaceStyle.SetOutput(output, request.IsCancellationRequested ? "Canceled." : "Git operation timed out.",
                !request.IsCancellationRequested);
            Report(output.Text, request.IsCancellationRequested ? "cancel" : "fail");
        }
        catch (Exception error)
        {
            WorkspaceStyle.SetOutput(output, error.Message, failed: true);
            Report("failed", "fail");
        }
        finally
        {
            active = null;
            cancel.IsEnabled = false;
            operation.IsEnabled = run.IsEnabled = true;
        }
    }
}
