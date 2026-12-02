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
    private readonly Entry reference = new() { Placeholder = "Branch or tag name" };
    private readonly Label output = new() { FontFamily = "Consolas" };
    private readonly Button run = new() { Text = "Run" };
    private readonly Button cancel = new() { Text = "Cancel", IsEnabled = false };
    private readonly string directory;
    private CancellationTokenSource? active;

    public GitPage(ContentPage host, string directory) : base(host)
    {
        this.directory = directory;
        operation.SelectedIndexChanged += (_, _) => reference.IsVisible = operation.SelectedIndex >= 7 && operation.SelectedIndex != 12;
        operation.SelectedIndex = 0;
        run.Clicked += async (_, _) =>
        {
            if (operation.SelectedItem is string command)
                await Execute(command, reference.Text?.Trim() ?? "", operation.SelectedIndex >= 5);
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
            var name = await Host.DisplayPromptAsync("New branch", "Branch name", "Create", "Cancel");
            if (!string.IsNullOrWhiteSpace(name) && IsLoaded)
                await Execute("Create branch", name.Trim(), false);
        };
        Content = WorkspaceStyle.Stack(
            WorkspaceStyle.Section("Repository", new Label { Text = directory, LineBreakMode = LineBreakMode.CharacterWrap },
                WorkspaceStyle.Actions(Quick("Fetch", "Fetch"), Quick("Pull", "Pull", true), Quick("Push", "Push", true), newBranch),
                operation, reference, WorkspaceStyle.Actions(run, cancel)),
            WorkspaceStyle.Output(output));
        Loaded += async (_, _) =>
        {
            if (active is null && output.Text is null)
                await Execute("Status", "", false);
        };
    }

    internal override void Deactivate()
    {
        active?.Cancel();
    }

    private async Task Execute(string command, string name, bool confirm)
    {
        if (active is not null)
            return;
        using var request = new CancellationTokenSource();
        active = request;
        operation.IsEnabled = reference.IsEnabled = run.IsEnabled = false;
        cancel.IsEnabled = true;
        try
        {
            if (confirm &&
                !await Host.DisplayAlertAsync(command, $"Run this Git operation in {directory}?", "Continue", "Cancel"))
                return;
            output.Text = await GitStatus.RunAsync(directory, command, name, request.Token);
            if (output.Text.Length == 0)
                output.Text = "Completed.";
        }
        catch (OperationCanceledException)
        {
            output.Text = request.IsCancellationRequested ? "Canceled." : "Git operation timed out.";
        }
        catch (Exception error) { output.Text = error.Message; }
        finally
        {
            active = null;
            cancel.IsEnabled = false;
            operation.IsEnabled = reference.IsEnabled = run.IsEnabled = true;
        }
    }
}
