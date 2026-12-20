using System.Text.Json.Nodes;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using ProdKeeper.Core;

namespace ProdKeeper;

public sealed class ReportsPage : WorkspaceView
{
    private readonly EncryptedProfile profile;
    private readonly Picker project = new() { WidthRequest = 180 };
    private readonly DatePicker start = new() { Date = DateTime.Today.AddDays(-29) };
    private readonly DatePicker end = new() { Date = DateTime.Today };
    private readonly VerticalStackLayout results = new() { Spacing = 14 };
    private string summary = "";

    public ReportsPage(ContentPage host, EncryptedProfile profile) : base(host)
    {
        this.profile = profile;
        var choices = new List<Choice> { new(null, "All projects") };
        choices.AddRange((profile.ReadProjects()["projects"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(item => new Choice(ProjectOperations.Text(item, "id"), ProjectOperations.Text(item, "name"))));
        if (choices.Count == 1)
        {
            Content = WorkspaceStyle.Section("Add a project first", new Label { Text = "Reports are built from your tasks and operation history." });
            return;
        }
        project.ItemsSource = choices;
        project.SelectedIndex = 0;
        var refresh = new Button { Text = "Run report", Style = WorkspaceStyle.Get("PrimaryButton") };
        refresh.Clicked += (_, _) => Render();
        var copy = new Button { Text = "Copy summary" };
        copy.Clicked += async (_, _) => await Clipboard.Default.SetTextAsync(summary);
        Content = WorkspaceStyle.Stack(
            WorkspaceStyle.Actions(
                new HorizontalStackLayout { Spacing = 8, Children = { new Label { Text = "Project", VerticalOptions = LayoutOptions.Center }, project } },
                new HorizontalStackLayout { Spacing = 8, Children = { new Label { Text = "From", VerticalOptions = LayoutOptions.Center }, start } },
                new HorizontalStackLayout { Spacing = 8, Children = { new Label { Text = "To", VerticalOptions = LayoutOptions.Center }, end } },
                refresh, copy),
            results);
        Render();
    }

    private void Render()
    {
        results.Children.Clear();
        try
        {
            var first = start.Date ?? DateTime.Today;
            var last = end.Date ?? DateTime.Today;
            var report = ActivityReport.Build(profile.ReadProjects(), (project.SelectedItem as Choice)?.Id, first, last);
            summary = report.Summary;
            results.Children.Add(new Label { Text = $"{first:d} to {last:d} · compared with the previous period", FontSize = 12.5 });
            var tiles = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap };
            foreach (var metric in report.Metrics)
            {
                var previous = $"Previous period {metric.Previous}";
                var tile = WorkspaceStyle.Section(metric.Label, new Label { Text = metric.Current.ToString(), Style = WorkspaceStyle.Get("PageHeading") },
                    new Label { Text = metric.Detail.Length == 0 ? previous : $"{previous} · {metric.Detail}", FontSize = 12 });
                tile.MinimumWidthRequest = 195;
                tile.Margin = new Thickness(0, 0, 10, 10);
                FlexLayout.SetGrow(tile, 1);
                tiles.Children.Add(tile);
            }
            results.Children.Add(tiles);
            View[] completed = report.Completed.Count == 0 ? [new Label { Text = "No tasks completed in this period." }]
                : report.Completed.Select(title => (View)new Label { Text = title }).ToArray();
            results.Children.Add(WorkspaceStyle.Section("Completed tasks", completed));
        }
        catch (Exception error)
        {
            summary = "";
            results.Children.Add(new Label { Text = error.Message });
        }
    }

    private sealed record Choice(string? Id, string Name)
    {
        public override string ToString() => Name;
    }
}
