
using System.Text.Json.Nodes;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using static ProdKeeper.WorkspaceStyle;

namespace ProdKeeper;

public partial class MainPage
{
    private void RenderSettings(int selected = 0)
    {
        SettingsPanel.Children.Clear();
        var pages = new List<(string Title, View Content)>();
        void AddPage(string title, params View[] controls) =>
            pages.Add((title, Section("", controls)));
        var preferences = profile.ReadProjects()["settings"];
        var theme = (string?)preferences?["theme"] ?? "dark";
        var themes = new[] { ("system", "Match system"), ("light", "Light"), ("dark", "Dark") };
        var appearance = themes.Select(item => ActionButton(item.Item2, () =>
        {
            try
            {
                var data = profile.ReadProjects();
                var settings = (JsonObject)(data["settings"] ??= new JsonObject());
                settings["theme"] = item.Item1;
                profile.SaveProjects(data);
                ApplyTheme(item.Item1);
                RenderSettings(selected);
            }
            catch (Exception error) { Status.Text = error.Message; }
        }, theme == item.Item1 ? "PrimaryButton" : null)).ToArray();
        AddPage("Appearance", Actions(appearance));
        AddPage("Security and master password",
            Caption("Projects, activity and secrets are encrypted on disk."),
            Actions(ActionButton("Lock now", () => OnLock(null, EventArgs.Empty), "PrimaryButton"),
                ActionButton("Change master password", () => OnPasswordSettings(null, EventArgs.Empty))));
        var limits = new[] { 0, 1, 2, 3, 4, 5, 6, 8 };
        var current = (int?)preferences?["wip"] ?? 3;
        if (!limits.Contains(current))
            limits = [..limits, current];
        var wip = new Picker { Title = "Work in progress limit",
            ItemsSource = limits.Select(value => value == 0 ? "Off" : $"{value} {(value == 1 ? "task" : "tasks")}").ToArray(),
            SelectedIndex = Array.IndexOf(limits, current), HorizontalOptions = LayoutOptions.Start };
        wip.SelectedIndexChanged += (_, _) =>
        {
            if (wip.SelectedIndex < 0)
                return;
            try
            {
                var data = profile.ReadProjects();
                var settings = (JsonObject)(data["settings"] ??= new JsonObject());
                settings["wip"] = limits[wip.SelectedIndex];
                profile.SaveProjects(data);
            }
            catch (Exception error) { Status.Text = error.Message; }
        };
        AddPage("Tasks",
            Caption("Warn when too many tasks are in progress across all projects. Blocked tasks do not count."), wip);
        var notify = new Switch
        {
            IsToggled = (bool?)preferences?["notifyOn"] ?? true,
            HorizontalOptions = LayoutOptions.Start
        };
        notify.Toggled += (_, _) =>
        {
            if (!profile.IsUnlocked)
                return;
            try
            {
                var data = profile.ReadProjects();
                var settings = (JsonObject)(data["settings"] ??= new JsonObject());
                settings["notifyOn"] = notify.IsToggled;
                profile.SaveProjects(data);
                SyncAlerts();
            }
            catch (Exception error) { Status.Text = error.Message; }
        };
        AddPage("Notifications",
            Caption("Show a Windows notification when a new critical alert appears, such as a failed deploy, a failed backup or an unhealthy site. The tray icon always shows the current status."),
            new HorizontalStackLayout
            {
                Spacing = 8,
                Children = { notify, new Label { Text = "Windows notifications for critical alerts", VerticalOptions = LayoutOptions.Center } }
            });
        var healthIntervals = new[] { 0, 1, 5, 15, 60 };
        var healthCurrent = (int?)preferences?["healthMin"] ?? 5;
        if (!healthIntervals.Contains(healthCurrent))
            healthCurrent = 5;
        var health = new Picker
        {
            ItemsSource = new[] { "Off", "Every 1 minute", "Every 5 minutes", "Every 15 minutes", "Every hour" },
            SelectedIndex = Array.IndexOf(healthIntervals, healthCurrent),
            HorizontalOptions = LayoutOptions.Start
        };
        health.SelectedIndexChanged += (_, _) =>
        {
            if (health.SelectedIndex < 0)
                return;
            try
            {
                var data = profile.ReadProjects();
                var settings = (JsonObject)(data["settings"] ??= new JsonObject());
                settings["healthMin"] = healthIntervals[health.SelectedIndex];
                profile.SaveProjects(data);
                RestartHealthTimer();
                SyncAlerts();
            }
            catch (Exception error) { Status.Text = error.Message; }
        };
        AddPage("Health monitoring",
            Caption("How often sites are checked automatically. Failed checks appear in Alerts and as Windows notifications."), health);
        AddPage("Encrypted backup",
            Caption("An encrypted backup contains your project data and secrets."),
            Actions(ActionButton("Save backup", () => OnExport(null, EventArgs.Empty), "PrimaryButton"),
                ActionButton("Import previous profile", () => OnRestorePrevious(null, EventArgs.Empty))));
        AddPage("System information",
            Caption("Data folder"), new Label { Text = FileSystem.AppDataDirectory, FontFamily = "Consolas", LineBreakMode = LineBreakMode.CharacterWrap });

        var categories = new Picker
        {
            Title = "Settings category",
            ItemsSource = pages.Select(page => page.Title).ToArray(),
            SelectedIndex = selected,
            HorizontalOptions = LayoutOptions.Start,
            MinimumWidthRequest = 260
        };
        var body = new ContentView { Content = pages[selected].Content };
        categories.SelectedIndexChanged += (_, _) =>
        {
            if (categories.SelectedIndex < 0 || section != "Settings" || !SettingsPanel.Children.Contains(categories))
                return;
            selected = categories.SelectedIndex;
            Remember(new Visit("Settings", Category: selected));
            body.Content = pages[selected].Content;
            Reveal(body);
            Status.Text = "";
            _ = MainScroll.ScrollToAsync(0, 0, false);
        };
        SettingsPanel.Children.Add(categories);
        SettingsPanel.Children.Add(body);
    }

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
        var rows = new VerticalStackLayout { Spacing = 0 };
        var count = Caption("");
        count.VerticalOptions = LayoutOptions.Center;
        var clear = ActionButton("Clear all", async () =>
        {
            if (!await DisplayAlertAsync("Clear operation history", "Clear the history of all operations?", "Clear", "Cancel") || !profile.IsUnlocked)
                return;
            try
            {
                var latest = profile.ReadProjects();
                latest["history"] = new JsonArray(Records(latest, "history").Where(item => Field(item, "status") == "running")
                    .Select(item => item.DeepClone()).ToArray());
                profile.SaveProjects(latest);
                RenderHistory();
            }
            catch (Exception error) { Status.Text = error.Message; }
        }, "DangerButton");
        kind.WidthRequest = 160;
        project.WidthRequest = 184;
        HistoryPanel.Children.Add(Toolbar(Actions(project, kind, count), clear));
        HistoryPanel.Children.Add(Panel(rows, new Thickness(16)));

        void Update()
        {
            rows.Children.Clear();
            if (kind.SelectedItem is not Choice selectedKind || project.SelectedItem is not Choice selectedProject)
                return;
            var matches = Records(data, "history").Where(item =>
                         (selectedKind.Id.Length == 0 || Field(item, "kind") == selectedKind.Id ||
                          selectedKind.Id == "database-restore" && Field(item, "kind") == "dbrestore") &&
                         (selectedProject.Id.Length == 0 || Field(item, "projectId") == selectedProject.Id)).ToArray();
            count.Text = matches.Length > 150 ? $"150 of {matches.Length} entries" : $"{matches.Length} {(matches.Length == 1 ? "entry" : "entries")}";
            foreach (var item in matches.Take(150))
            {
                var name = projects.Find(choice => choice.Id == Field(item, "projectId"))?.Label ?? "";
                var title = Field(item, "title", Field(item, "kind"));
                var detail = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto)],
                    ColumnSpacing = 12, Padding = new Thickness(4, 8) };
                detail.Add(new VerticalStackLayout { Children = { new Label { Text = title }, Caption(name) } });
                var state = Field(item, "status");
                var badge = Caption(state switch
                {
                    "ok" => "Success", "fail" => "Failed", "cancel" or "killed" => "Stopped", _ => state
                });
                if (state == "ok")
                    badge.SetAppThemeColor(Label.TextColorProperty, Color.FromArgb("#686868"), Color.FromArgb("#999999"));
                if (state == "fail")
                    badge.SetAppThemeColor(Label.TextColorProperty, Color.FromArgb("#181818"), Color.FromArgb("#FAFAFA"));
                badge.VerticalOptions = LayoutOptions.Center;
                detail.Add(badge, 1);
                void OpenLog()
                {
                    var log = Field(item, "log", Field(item, "error"));
                    var output = new Label { Text = log.Length == 0 ? "No output was recorded." : log, FontFamily = "Consolas" };
                    ShowDialog(title, Caption(badge.Text), Output(output, scrollable: true), Actions(ActionButton("Close", CloseDialog)));
                }
                var open = ActionButton("Log", OpenLog, "NavButton");
                ToolTipProperties.SetText(open, "View operation log");
                detail.Add(open, 2);
                if (rows.Children.Count > 0)
                    rows.Children.Add(Divider());
                rows.Children.Add(detail);
            }
            if (rows.Children.Count == 0)
                rows.Children.Add(Caption(selectedKind.Id.Length > 0 || selectedProject.Id.Length > 0 ? "No operations match these filters." : "No operations recorded yet."));
        }

        kind.SelectedIndexChanged += (_, _) => Update();
        project.SelectedIndexChanged += (_, _) => Update();
        Update();
    }

    private void RenderVault()
    {
        VaultRows.Children.Clear();
        var projectId = section == "Project" ? (Projects.SelectedItem as Choice)?.Id : null;
        var description = Caption(projectId is null ? "All encrypted items" : "Project and global items");
        description.VerticalOptions = LayoutOptions.Center;
        VaultRows.Children.Add(Toolbar(description,
            ActionButton("+ New item", () => OnNewVault(null, EventArgs.Empty), "PrimaryButton")));
        var projects = Records(profile.ReadProjects(), "projects").ToArray();
        var rows = new VerticalStackLayout();
        foreach (var item in Records(profile.ReadVault(), "entries"))
        {
            var id = Field(item, "id");
            var owner = projects.FirstOrDefault(project => Field(project, "id") == Field(item, "projectId"));
            if (projectId is not null && Field(item, "projectId") is var entryProject && entryProject.Length > 0 && entryProject != projectId)
                continue;
            var category = Array.IndexOf(VaultKinds, Field(item, "kind"));
            var kind = category >= 0 ? (string)VaultKind.ItemsSource[category]! : "Other";
            var caption = string.Join("  ·  ", new[] { kind, owner is null ? "Global" : Field(owner, "name"), Field(item, "username"), Field(item, "url") }
                .Where(text => text.Length != 0));
            var row = new Grid
            {
                ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto)],
                ColumnSpacing = 12, Padding = new Thickness(4, 8)
            };
            row.Add(new VerticalStackLayout { Children = { new Label { Text = Field(item, "label"), FontAttributes = FontAttributes.Bold }, Caption(caption) } });
            var hasSecret = Field(item, "secret").Length > 0;
            const string mask = "••••••••••";
            var value = Caption(hasSecret ? mask : "—");
            value.VerticalOptions = LayoutOptions.Center;
            value.MaximumWidthRequest = 180;
            value.LineBreakMode = LineBreakMode.TailTruncation;
            row.Add(value, 1);
            if (hasSecret)
            {
                var revision = 0;
                var reveal = ActionButton("Show", async () =>
                {
                    var current = ++revision;
                    if (value.Text != mask)
                    {
                        value.Text = mask;
                        return;
                    }
                    try
                    {
                        if (!profile.IsUnlocked)
                            return;
                        value.Text = ReadVaultSecret(id) ?? mask;
                        await Task.Delay(TimeSpan.FromSeconds(15));
                        if (current == revision)
                            value.Text = mask;
                    }
                    catch (Exception error) { Status.Text = error.Message; }
                }, "NavButton");
                ToolTipProperties.SetText(reveal, "Show or hide secret");
                row.Add(reveal, 2);
                var copy = ActionButton("Copy", async () =>
                {
                    try
                    {
                        if (profile.IsUnlocked && ReadVaultSecret(id) is { } secret)
                            await Clipboard.Default.SetTextAsync(secret);
                    }
                    catch (Exception error) { Status.Text = error.Message; }
                }, "NavButton");
                ToolTipProperties.SetText(copy, "Copy secret");
                row.Add(copy, 3);
            }
            row.Add(ActionButton("Edit", () =>
            {
                if (VaultEntries.ItemsSource is List<Choice> choices)
                    VaultEntries.SelectedItem = choices.Find(choice => choice.Id == id);
                ShowVaultEditor("Edit item");
            }, "NavButton"), 4);
            if (rows.Children.Count > 0)
                rows.Children.Add(Divider());
            rows.Children.Add(row);
        }
        if (rows.Children.Count == 0)
            rows.Children.Add(Caption("No vault entries"));
        VaultRows.Children.Add(Panel(rows, new Thickness(16)));
    }

    private string? ReadVaultSecret(string id) =>
        (string?)Records(profile.ReadVault(), "entries").FirstOrDefault(item => Field(item, "id") == id)?["secret"];
}
