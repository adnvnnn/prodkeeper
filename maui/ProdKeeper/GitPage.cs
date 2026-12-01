using ProdKeeper.Core;

namespace ProdKeeper;

public sealed class GitPage : ContentPage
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

    public GitPage(string directory)
    {
        this.directory = directory;
        Title = "Git";
        operation.SelectedIndexChanged += (_, _) => reference.IsVisible = operation.SelectedIndex >= 7 && operation.SelectedIndex != 12;
        operation.SelectedIndex = 0;
        run.Clicked += OnRun;
        cancel.Clicked += (_, _) => active?.Cancel();
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = 24, Spacing = 12,
                Children =
                {
                    new Label { Text = directory }, operation, reference,
                    new HorizontalStackLayout { Spacing = 12, Children = { run, cancel } },
                    output
                }
            }
        };
    }

    protected override void OnDisappearing()
    {
        active?.Cancel();
        base.OnDisappearing();
    }

    private async void OnRun(object? sender, EventArgs e)
    {
        if (active is not null || operation.SelectedItem is not string command)
            return;
        var name = reference.Text?.Trim() ?? "";
        using var request = new CancellationTokenSource();
        active = request;
        operation.IsEnabled = reference.IsEnabled = run.IsEnabled = false;
        cancel.IsEnabled = true;
        try
        {
            if (operation.SelectedIndex >= 5 &&
                !await DisplayAlertAsync(command, $"Run this Git operation in {directory}?", "Continue", "Cancel"))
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
