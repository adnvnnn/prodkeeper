using System.Text.Json.Nodes;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using ProdKeeper.Core;

namespace ProdKeeper;

public sealed class ReportsPage : WorkspaceView
{
    private readonly Picker project = new() { WidthRequest = 180 };
    private readonly DatePicker start = DateField(DateTime.Today.AddDays(-29));
    private readonly DatePicker end = DateField(DateTime.Today);
    private readonly VerticalStackLayout results = new() { Spacing = 14 };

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
            if (last < first)
            {
                WorkspaceStyle.FieldError(end, "Choose a later end date.");
                return;
            }
            var id = (project.SelectedItem as Choice)?.Id;
            ((MainPage)Host).LoadReport(id, first, last, (_, report) => Render(report, first, last));
        };
        SemanticProperties.SetDescription(project, "Project");
        SemanticProperties.SetDescription(start, "From");
        SemanticProperties.SetDescription(end, "To");
        start.DateSelected += (_, _) => WorkspaceStyle.ClearFieldError(end);
        var range = new HorizontalStackLayout
        {
            Spacing = 6,
            Children = { start, new Label { Text = "→", FontSize = 16 },
                new VerticalStackLayout { WidthRequest = 160, Children = { end } } }
        };
        var filters = WorkspaceStyle.Actions(project, range);
        var toolbar = WorkspaceStyle.Toolbar(filters, refresh);
        Content = WorkspaceStyle.Stack(toolbar, results);
        var today = DateTime.Today;
        Render(initial ?? ActivityReport.Build(data, null, today.AddDays(-29), today), today.AddDays(-29), today);
    }

    private static DatePicker DateField(DateTime date) => new()
    {
        Date = date, Format = "dd MMM yyyy", WidthRequest = 160, HeightRequest = 40
    };

    private void Render(ActivityReport.Report report, DateTime first, DateTime last)
    {
        results.Children.Clear();
        try
        {
            var summary = WorkspaceStyle.Actions(report.Metrics.Select(MetricRow).ToArray());
            summary.JustifyContent = Microsoft.Maui.Layouts.FlexJustify.SpaceAround;
            SemanticProperties.SetDescription(summary, "Summary");
            results.Children.Add(WorkspaceStyle.Panel(summary, new Thickness(8, 8, 0, 6)));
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
            var header = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)] };
            header.Add(new Label { Text = "Completed tasks", FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center });
            if (report.Completed.Count > 0)
            {
                var copyTasks = new Button
                {
                    Text = "\uE8C8", FontFamily = "Segoe MDL2 Assets", FontSize = 13, Padding = 0,
                    WidthRequest = 32, HeightRequest = 32, MinimumWidthRequest = 0, MinimumHeightRequest = 0,
                    Style = WorkspaceStyle.Get("NavButton")
                };
                ToolTipProperties.SetText(copyTasks, "Copy completed tasks");
                SemanticProperties.SetDescription(copyTasks, "Copy completed tasks");
                copyTasks.Clicked += async (_, _) =>
                    await Clipboard.Default.SetTextAsync(string.Join(Environment.NewLine, report.Completed));
                header.Add(copyTasks, 1);
            }
            var list = new VerticalStackLayout { Spacing = 12 };
            if (report.Completed.Count == 0)
                list.Children.Add(new Label { Text = "No tasks completed in this period." });
            else
                foreach (var title in report.Completed)
                    list.Children.Add(new Label { Text = title });
            results.Children.Add(WorkspaceStyle.Panel(new VerticalStackLayout { Spacing = 12, Children = { header, list } },
                new Thickness(16, 14)));
        }
        catch (Exception error)
        {
            results.Children.Add(WorkspaceStyle.ResultLabel("fail", error.Message));
        }
    }

    private static View MetricRow(ActivityReport.Metric metric)
    {
        var change = metric.Previous == 0
            ? (metric.Current == 0 ? 0 : 100)
            : (int)Math.Round((metric.Current - metric.Previous) * 100d / metric.Previous, MidpointRounding.AwayFromZero);
        var trend = new Label
        {
            Text = change > 0 ? $"▲ {change}%" : change < 0 ? $"▼ {-change}%" : "0%",
            FontSize = 11,
            IsVisible = change != 0,
            VerticalOptions = LayoutOptions.Center
        };
        trend.SetAppThemeColor(Label.TextColorProperty,
            change > 0 ? Color.FromArgb("#138A5A") : change < 0 ? Color.FromArgb("#D62C3B") : Color.FromArgb("#595959"),
            change > 0 ? Color.FromArgb("#3ECF8E") : change < 0 ? Color.FromArgb("#F0525F") : Color.FromArgb("#B9B9B9"));
        ToolTipProperties.SetText(trend, $"Previous period: {metric.Previous}");
        var caption = new Label { Text = metric.Label, FontSize = 12, VerticalOptions = LayoutOptions.Center };
        caption.SetAppThemeColor(Label.TextColorProperty, Color.FromArgb("#595959"), Color.FromArgb("#B9B9B9"));
        var values = new HorizontalStackLayout
        {
            Spacing = 5,
            Children =
            {
                caption,
                new Label { Text = metric.Current.ToString("N0"), FontSize = 13, FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center },
                trend
            }
        };
        FlexLayout.SetShrink(values, 0);
        return values;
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
