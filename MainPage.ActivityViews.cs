
namespace ProdKeeper;

public partial class MainPage
{
    private void RenderHistory()
    {
        HistoryPanel.Children.Clear();
        var data = profile.ReadProjects();
        var projects = Records(data, "projects").Select(item => new Choice(Field(item, "id"), Field(item, "name"))).ToList();
        projects.Insert(0, new Choice("", "All projects"));
        var types = new List<Choice>
        {
            new("", "All types"), new("deploy", "Deploy"), new("backup", "Backup"),
            new("dbupdate", "Database update"), new("database-restore", "Database restore"),
            new("publish", "Publish"), new("git", "Git"), new("run", "Run"),
            new("build", "Build"), new("test", "Test"), new("plan", "Plan"),
            new("rollback", "Rollback"), new("health", "Health check")
        };
        var kind = new Picker { ItemsSource = types, SelectedIndex = 0 };
        var project = new Picker { ItemsSource = projects, SelectedIndex = 0 };
        var rows = new VerticalStackLayout { Spacing = 8 };
        HistoryPanel.Children.Add(new HorizontalStackLayout { Spacing = 8, Children = { kind, project } });
        HistoryPanel.Children.Add(Panel(rows, new Thickness(16)));

        void Update()
        {
            rows.Children.Clear();
            if (kind.SelectedItem is not Choice selectedKind || project.SelectedItem is not Choice selectedProject)
                return;
            foreach (var item in Records(data, "history").Where(item =>
                         (selectedKind.Id.Length == 0 || Field(item, "kind") == selectedKind.Id ||
                          selectedKind.Id == "database-restore" && Field(item, "kind") == "dbrestore") &&
                         (selectedProject.Id.Length == 0 || Field(item, "projectId") == selectedProject.Id)).Take(150))
            {
                var name = projects.Find(choice => choice.Id == Field(item, "projectId"))?.Label ?? "";
                var title = Field(item, "title", Field(item, "kind"));
                var detail = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 12 };
                detail.Add(new VerticalStackLayout { Children = { new Label { Text = title }, Caption(name) } });
                detail.Add(Caption(Field(item, "status") switch
                {
                    "ok" => "Success", "fail" => "Failed", "cancel" or "killed" => "Stopped", var state => state
                }), 1);
                rows.Children.Add(Panel(detail, new Thickness(12, 8), raised: true));
            }
            if (rows.Children.Count == 0)
                rows.Children.Add(Caption("No operations recorded yet"));
        }

        kind.SelectedIndexChanged += (_, _) => Update();
        project.SelectedIndexChanged += (_, _) => Update();
        Update();
    }

    private void RenderVault()
    {
        VaultRows.Children.Clear();
        VaultRows.Children.Add(Caption("All items are encrypted with your master password and AES-256."));
        VaultRows.Children.Add(ActionButton("+ Add entry", () => OnNewVault(null, EventArgs.Empty), "PrimaryButton"));
        var projects = Records(profile.ReadProjects(), "projects").ToArray();
        var rows = new VerticalStackLayout { Spacing = 8 };
        foreach (var item in Records(profile.ReadVault(), "entries"))
        {
            var id = Field(item, "id");
            var owner = projects.FirstOrDefault(project => Field(project, "id") == Field(item, "projectId"));
            var category = Array.IndexOf(VaultKinds, Field(item, "kind"));
            var kind = category >= 0 ? (string)VaultKind.ItemsSource[category]! : "Other";
            var caption = string.Join("  ·  ", new[] { kind, owner is null ? "Global" : Field(owner, "name"), Field(item, "username"), Field(item, "url") }
                .Where(text => text.Length != 0));
            var row = new Grid
            {
                ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto)],
                ColumnSpacing = 12
            };
            row.Add(new VerticalStackLayout { Children = { new Label { Text = Field(item, "label"), FontAttributes = FontAttributes.Bold }, Caption(caption) } });
            row.Add(Caption(Field(item, "secret").Length > 0 ? "••••••••••" : "—"), 1);
            row.Add(ActionButton("Edit", () =>
            {
                if (VaultEntries.ItemsSource is List<Choice> choices)
                    VaultEntries.SelectedItem = choices.Find(choice => choice.Id == id);
                VaultEditor.IsVisible = true;
            }), 2);
            rows.Children.Add(Panel(row, new Thickness(12, 8), raised: true));
        }
        if (rows.Children.Count == 0)
            rows.Children.Add(Caption("No vault entries"));
        VaultRows.Children.Add(Panel(rows, new Thickness(16)));
    }
}
