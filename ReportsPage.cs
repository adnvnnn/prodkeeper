using System.Text.Json.Nodes;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using ProdKeeper.Core;

namespace ProdKeeper;

public sealed class ReportsPage : ContentPage
{
    private readonly EncryptedProfile profile;
    private readonly Picker project = new() { Title = "Project" };
    private readonly DatePicker start = new() { Date = DateTime.Today.AddDays(-29) };
    private readonly DatePicker end = new() { Date = DateTime.Today };
    private readonly Label summary = new();

    public ReportsPage(EncryptedProfile profile)
    {
        this.profile = profile;
        Title = "Activity reports";
        var choices = new List<Choice> { new(null, "All projects") };
        choices.AddRange((profile.ReadProjects()["projects"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(item => new Choice(ProjectOperations.Text(item, "id"), ProjectOperations.Text(item, "name"))));
        project.ItemsSource = choices;
        project.SelectedIndex = 0;
        var refresh = new Button { Text = "Run report" };
        refresh.Clicked += (_, _) => Render();
        var copy = new Button { Text = "Copy summary" };
        copy.Clicked += async (_, _) => await Clipboard.Default.SetTextAsync(summary.Text);
        Content = new ScrollView
        {
            Content = new VerticalStackLayout
            {
                Padding = 24, Spacing = 12,
                Children =
                {
                    project,
                    new HorizontalStackLayout { Spacing = 10, Children = { new Label { Text = "From" }, start, new Label { Text = "To" }, end } },
                    new HorizontalStackLayout { Spacing = 10, Children = { refresh, copy } },
                    summary
                }
            }
        };
        Render();
    }

    private void Render()
    {
        try
        {
            summary.Text = ActivityReport.Summarize(profile.ReadProjects(), (project.SelectedItem as Choice)?.Id,
                start.Date ?? DateTime.Today, end.Date ?? DateTime.Today);
        }
        catch (Exception error) { summary.Text = error.Message; }
    }

    private sealed record Choice(string? Id, string Name)
    {
        public override string ToString() => Name;
    }
}
