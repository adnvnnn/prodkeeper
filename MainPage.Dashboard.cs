using System.Text.Json.Nodes;
using static ProdKeeper.WorkspaceStyle;

namespace ProdKeeper;

public partial class MainPage
{
    private static string ProjectTabTitle(string key) => key switch
    {
        "tasks" => "Tasks",
        "sprints" => "Sprints",
        "git" => "Git & branches",
        "flags" => "Feature flags",
        "publish" => "Publish",
        "deploy" => "Deploy",
        "status" => "Live status",
        "ci" => "CI/CD",
        "release" => "Releases",
        "db" => "Databases",
        "backup" => "Backup",
        "vault" => "Vault",
        "settings" => "Operations",
        _ => key
    };

    private View ProjectDashboard(string id, JsonObject? data = null)
    {
        data ??= profile.ReadProjects();
        var project = Records(data, "projects").FirstOrDefault(p => Field(p, "id") == id);
        if (project is null)
            return Caption("Project unavailable.");

        var open = Records(project, "tasks").Count(task => Field(task, "status") != "done");
        var failed = Records(project, "envs")
            .Where(site => Field(site, "url").Length > 0 || Field(site, "checkUrl").Length > 0)
            .Count(site => (bool?)(data["checks"]?[Field(site, "id")] as JsonArray)?.LastOrDefault()?["ok"] == false);

        return AdaptiveGrid([
            DashboardCard("tasks", "\uE9D5", open > 0 ? $"{open} open" : null),
            DashboardCard("sprints", "\uE787"),
            DashboardCard("git", "\uE8F1"),
            DashboardCard("flags", "\uE7C1"),
            DashboardCard("publish", "\uE7B8"),
            DashboardCard("deploy", "\uE898"),
            DashboardCard("status", "\uE9D9", failed > 0 ? $"{failed} failed" : null),
            DashboardCard("ci", "\uE895"),
            DashboardCard("release", "\uE8EC"),
            DashboardCard("db", "\uE950"),
            DashboardCard("backup", "\uE74E"),
            DashboardCard("vault", "\uE72E"),
            DashboardCard("settings", "\uE768")
        ], 230);
    }

    private View DashboardCard(string key, string glyph, string? summary = null)
    {
        var title = ProjectTabTitle(key);
        var card = new Grid { HeightRequest = 56 };
        var button = ActionButton("", () =>
        {
            if (key is "git" or "status" or "vault" || key == "tasks" && taskKey != CurrentTaskKey(true))
                LoadTab(key, data => ShowProjectTab(key, data: data));
            else
                LoadTab(key, () => ShowProjectTab(key));
        }, "NavButton");
        button.HeightRequest = 56;
        button.VerticalOptions = LayoutOptions.Fill;
        SemanticProperties.SetDescription(button, summary is null ? title : $"{title}, {summary}");
        card.Add(button);

        var content = new Grid
        {
            InputTransparent = true, Padding = new Thickness(14, 0), ColumnSpacing = 10,
            ColumnDefinitions = [new(20), new(GridLength.Star), new(GridLength.Auto)]
        };
        content.Add(new Label { Text = glyph, FontFamily = "Segoe MDL2 Assets", FontSize = 18,
            VerticalOptions = LayoutOptions.Center, HorizontalOptions = LayoutOptions.Center });
        content.Add(new Label { Text = title, VerticalOptions = LayoutOptions.Center,
            LineBreakMode = LineBreakMode.TailTruncation }, 1);
        if (summary is not null)
        {
            var count = Caption(summary, 12);
            count.VerticalOptions = LayoutOptions.Center;
            if (key == "status")
                ApplyStatusColor(count, Label.TextColorProperty, "fail");
            content.Add(count, 2);
        }
        card.Add(content);
        var surface = Panel(card);
        surface.StrokeThickness = 0;
        return surface;
    }
}
