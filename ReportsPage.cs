using System.Text.Json.Nodes;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using ProdKeeper.Core;

namespace ProdKeeper;

public sealed class ReportsPage : WorkspaceView
{
    private readonly Picker project = new() { WidthRequest = 180 };
    private readonly DatePicker start = new() { Date = DateTime.Today.AddDays(-29) };
    private readonly DatePicker end = new() { Date = DateTime.Today };
    private readonly VerticalStackLayout results = new() { Spacing = 14 };
    private string summary = "";

    public ReportsPage(ContentPage host, EncryptedProfile profile, JsonObject? snapshot = null,
        ActivityReport.Report? initial = null) : base(host)
    {
        var choices = new List<Choice> { new(null, "All projects") };
        var data = snapshot ?? profile.ReadProjects();
        choices.AddRange((data["projects"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(item => new Choice(ProjectOperations.Text(item, "id"), ProjectOperations.Text(item, "name"))));
        if (choices.Count == 1)
        {
            Content = WorkspaceStyle.Section("Add a project first", new Label { Text = "Reports are built from your tasks and operation history." });
            return;
        }
        project.ItemsSource = choices;
        project.SelectedIndex = 0;
        var refresh = new Button { Text = "Run report", Style = WorkspaceStyle.Get("PrimaryButton") };
        refresh.Clicked += (_, _) =>
        {
            var first = start.Date ?? DateTime.Today;
            var last = end.Date ?? DateTime.Today;
            var id = (project.SelectedItem as Choice)?.Id;
            ((MainPage)Host).LoadReport(id, first, last, (_, report) => Render(report, first, last));
        };
        var copy = new Button { Text = "Copy summary" };
        copy.Clicked += async (_, _) => await Clipboard.Default.SetTextAsync(summary);
        Content = WorkspaceStyle.Stack(
            WorkspaceStyle.Toolbar(WorkspaceStyle.Actions(
                project,
                new HorizontalStackLayout { Spacing = 8, Children = { new Label { Text = "From", VerticalOptions = LayoutOptions.Center }, start } },
                new HorizontalStackLayout { Spacing = 8, Children = { new Label { Text = "To", VerticalOptions = LayoutOptions.Center }, end } }),
                new HorizontalStackLayout { Spacing = 8, Children = { copy, refresh } }),
            results);
        var today = DateTime.Today;
        Render(initial ?? ActivityReport.Build(data, null, today.AddDays(-29), today), today.AddDays(-29), today);
    }

    private void Render(ActivityReport.Report report, DateTime first, DateTime last)
    {
        results.Children.Clear();
        try
        {
            summary = report.Summary;
            results.Children.Add(new Label { Text = $"{first:d} to {last:d} · compared with the previous period", FontSize = 12.5 });
            var tiles = new List<View>();
            foreach (var metric in report.Metrics)
            {
                var previous = $"Previous period {metric.Previous}";
                var tile = WorkspaceStyle.Section(metric.Label, new Label { Text = metric.Current.ToString(), Style = WorkspaceStyle.Get("PageHeading") },
                    new Label { Text = metric.Detail.Length == 0 ? previous : $"{previous} · {metric.Detail}", FontSize = 12 });
                tiles.Add(tile);
            }
            results.Children.Add(WorkspaceStyle.AdaptiveGrid(tiles, 205));
            var labels = report.Buckets.Select(bucket => bucket.Label).ToArray();
            var tasksChart = new ChartView(labels,
            [
                report.Buckets.Select(bucket => bucket.Completed).ToArray(),
                report.Buckets.Select(bucket => bucket.Created).ToArray()
            ]);
            results.Children.Add(WorkspaceStyle.Section("Tasks created and completed",
                Legend(("Completed", 0), ("Created", 1)), tasksChart));
            var openChart = new ChartView(labels, [report.Buckets.Select(bucket => bucket.Open).ToArray()], line: true);
            results.Children.Add(WorkspaceStyle.Section("Open tasks at end of period", openChart));
            var opsChart = new ChartView(labels,
            [
                report.Buckets.Select(bucket => bucket.Deploys).ToArray(),
                report.Buckets.Select(bucket => bucket.DatabaseUpdates).ToArray(),
                report.Buckets.Select(bucket => bucket.Backups).ToArray(),
                report.Buckets.Select(bucket => bucket.Publishes).ToArray()
            ]);
            results.Children.Add(WorkspaceStyle.Section("Operations",
                Legend(("Deploy", 0), ("Database update", 1), ("Backup", 2), ("Publish", 3)), opsChart));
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

    private static View Legend(params (string Name, int Slot)[] items)
    {
        var row = new FlexLayout { Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, AlignItems = Microsoft.Maui.Layouts.FlexAlignItems.Center };
        foreach (var (name, slot) in items)
        {
            var swatch = new BoxView { WidthRequest = 10, HeightRequest = 10, CornerRadius = 2, VerticalOptions = LayoutOptions.Center, Margin = new Thickness(0, 0, 6, 0) };
            swatch.SetAppThemeColor(BoxView.ColorProperty, Color.FromArgb(ReportPalette.Series[slot].Light), Color.FromArgb(ReportPalette.Series[slot].Dark));
            row.Children.Add(new HorizontalStackLayout { Spacing = 0, Margin = new Thickness(0, 0, 14, 4), Children = { swatch, new Label { Text = name, FontSize = 12.5 } } });
        }
        return row;
    }

    private sealed record Choice(string? Id, string Name)
    {
        public override string ToString() => Name;
    }
}
