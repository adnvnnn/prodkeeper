
using System.Text.Json.Nodes;
using Microsoft.Maui.ApplicationModel.DataTransfer;
using static ProdKeeper.WorkspaceStyle;

namespace ProdKeeper;

public partial class MainPage
{
    private long settingsRevision = -1;
    private long historyRevision = -1;
    private int historyGeneration;

    private void RenderSettings(JsonObject? snapshot = null)
    {
        if (settingsRevision == profile.Revision && SettingsPanel.Children.Count > 0)
            return;
        settingsRevision = profile.Revision;
        SettingsPanel.Children.Clear();
        void AddSection(string title, params View[] controls) =>
            SettingsPanel.Children.Add(Section(title, controls));

        var preferences = (snapshot ?? profile.ReadProjects())["settings"];
        View Field(string label, View control) => new VerticalStackLayout
        {
            Spacing = 4,
            Children = { Caption(label, 12), control }
        };
        View OptionField(string key, int[] values, int current, Func<int, string> text, Action? afterSave = null)
        {
            var picker = new Picker { ItemsSource = values.Select(text).ToArray(), SelectedIndex = Array.IndexOf(values, current) };
            picker.SelectedIndexChanged += (_, _) =>
            {
                if (!profile.IsUnlocked || picker.SelectedIndex < 0 || values[picker.SelectedIndex] == current)
                    return;
                try
                {
                    var data = profile.ReadProjects();
                    var settings = (JsonObject)(data["settings"] ??= new JsonObject());
                    var value = values[picker.SelectedIndex];
                    settings[key] = value;
                    profile.SaveProjects(data);
                    current = value;
                    afterSave?.Invoke();
                }
                catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
            };
            return Field(label: key == "wip" ? "In-progress limit" : "Health checks", picker);
        }

        var themes = new[] { ("system", "Match system"), ("light", "Light"), ("dark", "Dark") };
        var theme = (string?)preferences?["theme"] ?? "dark";
        var appearance = new Picker
        {
            ItemsSource = themes.Select(item => item.Item2).ToArray(),
            SelectedIndex = Math.Max(0, Array.FindIndex(themes, item => item.Item1 == theme))
        };
        appearance.SelectedIndexChanged += (_, _) =>
        {
            if (!profile.IsUnlocked || appearance.SelectedIndex < 0)
                return;
            try
            {
                var value = themes[appearance.SelectedIndex].Item1;
                var data = profile.ReadProjects();
                var settings = (JsonObject)(data["settings"] ??= new JsonObject());
                settings["theme"] = value;
                profile.SaveProjects(data);
                ApplyTheme(value);
            }
            catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
        };
        var limits = new[] { 0, 1, 2, 3, 4, 5, 6, 8 };
        var current = (int?)preferences?["wip"] ?? 3;
        if (!limits.Contains(current))
            limits = [..limits, current];
        var healthIntervals = new[] { 0, 1, 5, 15, 60 };
        var healthCurrent = (int?)preferences?["healthMin"] ?? 5;
        if (!healthIntervals.Contains(healthCurrent))
            healthCurrent = 5;
        var notify = new Picker
        {
            ItemsSource = new[] { "On", "Off" },
            SelectedIndex = ((bool?)preferences?["notifyOn"] ?? true) ? 0 : 1
        };
        notify.SelectedIndexChanged += (_, _) =>
        {
            if (!profile.IsUnlocked || notify.SelectedIndex < 0)
                return;
            try
            {
                var data = profile.ReadProjects();
                var settings = (JsonObject)(data["settings"] ??= new JsonObject());
                settings["notifyOn"] = notify.SelectedIndex == 0;
                profile.SaveProjects(data);
                SyncAlerts();
            }
            catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
        };
        var general = new Grid
        {
            ColumnDefinitions = [new(GridLength.Star), new(GridLength.Star)],
            RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)],
            ColumnSpacing = 16,
            RowSpacing = 12
        };
        general.Add(Field("Appearance", appearance));
        general.Add(OptionField("wip", limits, current,
            value => value == 0 ? "Off" : $"{value} {(value == 1 ? "task" : "tasks")}"), 1);
        general.Add(OptionField("healthMin", healthIntervals, healthCurrent,
            value => value switch { 0 => "Off", 1 => "Every minute", 60 => "Every hour", _ => $"Every {value} minutes" },
            () =>
            {
                RestartHealthTimer();
                SyncAlerts();
            }), 0, 1);
        general.Add(Field("Notify critical alerts", notify), 1, 1);
        AddSection("General", general);
        AddSection("Security and data",
            Actions(ActionButton("Lock now", () => OnLock(null, EventArgs.Empty), "PrimaryButton"),
                ActionButton("Change master password", () => OnPasswordSettings(null, EventArgs.Empty)),
                ActionButton("Save backup", () => OnExport(null, EventArgs.Empty)),
                ActionButton("Import previous profile", () => OnRestorePrevious(null, EventArgs.Empty))),
            Caption("Projects, activity and secrets are encrypted on disk. Backups include all data and secrets."),
            Caption("Data folder: " + FileSystem.AppDataDirectory));
    }

    private void RenderHistory(JsonObject? snapshot = null)
    {
        if (historyRevision == profile.Revision && HistoryPanel.Children.Count > 0)
            return;
        var revision = profile.Revision;
        HistoryPanel.Children.Clear();
        var data = snapshot ?? profile.ReadProjects();
        var projects = Records(data, "projects").Select(item => new Choice(Field(item, "id"), Field(item, "name"))).ToList();
        var history = Records(data, "history").ToArray();
        data.Remove("history");
        var names = projects.ToLookup(choice => choice.Id, choice => choice.Label);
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
            catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
        }, "DangerButton");
        kind.WidthRequest = project.WidthRequest = 184;
        HistoryPanel.Children.Add(Toolbar(Actions(project, kind), clear));
        HistoryPanel.Children.Add(Panel(rows, new Thickness(16)));

        void Update()
        {
            var generation = ++historyGeneration;
            historyRevision = -1;
            rows.Children.Clear();
            if (kind.SelectedItem is not Choice selectedKind || project.SelectedItem is not Choice selectedProject)
                return;
            var matches = history.Where(item =>
                         (selectedKind.Id.Length == 0 || Field(item, "kind") == selectedKind.Id ||
                          selectedKind.Id == "database-restore" && Field(item, "kind") == "dbrestore") &&
                         (selectedProject.Id.Length == 0 || Field(item, "projectId") == selectedProject.Id)).ToArray();
            var pending = new Queue<Action>();
            foreach (var item in matches.Take(150))
                pending.Enqueue(() => AddRow(item));
            RenderRows(pending, () => generation == historyGeneration && section == "History",
                () => historyRevision = revision);

            void AddRow(JsonObject item)
            {
                var name = names[Field(item, "projectId")].FirstOrDefault() ?? "";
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

        void FilterChanged(object? sender, EventArgs args)
        {
            if (section != "History" || !rows.IsLoaded)
                return;
            ++historyGeneration;
            historyRevision = -1;
            LoadTab("History filter", Update);
        }
        kind.SelectedIndexChanged += FilterChanged;
        project.SelectedIndexChanged += FilterChanged;
        Update();
    }

    private void RenderVault(JsonObject? snapshot = null)
    {
        VaultRows.Children.Clear();
        var projectId = section == "Project" ? (Projects.SelectedItem as Choice)?.Id : null;
        var description = Caption(projectId is null ? "All encrypted items" : "Project and global items");
        description.VerticalOptions = LayoutOptions.Center;
        VaultRows.Children.Add(Toolbar(description,
            ActionButton("+ New item", () => OnNewVault(null, EventArgs.Empty), "PrimaryButton")));
        var projects = Records(snapshot ?? profile.ReadProjects(), "projects").ToLookup(project => Field(project, "id"));
        foreach (var project in projects.SelectMany(group => group))
        {
            var ownerId = Field(project, "id");
            if (projectId != null && projectId != ownerId) continue;
            foreach (var old in Records(project, "smsTemplates"))
            {
                var template = old.DeepClone().AsObject();
                VaultRows.Children.Add(ActionButton("Copy to Vault · " + Field(template, "name"), () =>
                {
                    VaultEntries.SelectedIndex = -1;
                    BuildVaultEditor("New template", profile.ReadProjects());
                    VaultKind.SelectedIndex = Array.IndexOf(VaultKinds, "template");
                    VaultOwner.SelectedItem = VaultOwner.ItemsSource.Cast<Choice>().First(c => c.Id == ownerId);
                    VaultLabel.Text = Field(template, "name");
                    FillTemplateFields(template, profile.ReadVault());
                }, "NavButton"));
            }
        }
        var rows = new VerticalStackLayout();
        var pending = new Queue<Action>();
        foreach (var item in Records(profile.ReadVault(), "entries"))
        {
            var id = Field(item, "id");
            var owner = projects[Field(item, "projectId")].FirstOrDefault();
            if (projectId is not null && Field(item, "projectId") is var entryProject && entryProject.Length > 0 && entryProject != projectId)
                continue;
            var category = Array.IndexOf(VaultKinds, Field(item, "kind"));
            var kind = category >= 0 ? (string)VaultKind.ItemsSource[category]! : "Other";
            var fields = VaultFields(Field(item, "kind"));
            var caption = string.Join("  ·  ", new[] { kind, owner is null ? "Global" : Field(owner, "name"),
                fields.User == null ? "" : Field(item, "username"), fields.Address == null ? "" : Field(item, "url") }
                .Where(text => text.Length != 0));
            var label = Field(item, "label");
            var hasSecret = VaultSecretValue(item).Length > 0;
            pending.Enqueue(() => AddEntry(id, label, caption, hasSecret));
        }
        if (pending.Count == 0)
            rows.Children.Add(Caption("No vault entries"));
        var panel = Panel(rows, new Thickness(16));
        VaultRows.Children.Add(panel);
        RenderRows(pending, () => panel.Parent == VaultRows);

        void EditItem(string id)
        {
            if (VaultEntries.ItemsSource is List<Choice> choices)
                VaultEntries.SelectedItem = choices.Find(choice => choice.Id == id);
            ShowVaultEditor("Edit item");
        }

        void AddEntry(string id, string label, string caption, bool hasSecret)
        {
            var row = new Grid
            {
                ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto), new(GridLength.Auto)],
                ColumnSpacing = 12, Padding = new Thickness(4, 8)
            };
            row.Add(new VerticalStackLayout { Children = { new Label { Text = label, FontAttributes = FontAttributes.Bold }, Caption(caption) } });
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
                    catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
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
                    catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
                }, "NavButton");
                ToolTipProperties.SetText(copy, "Copy secret");
                row.Add(copy, 3);
            }
            row.Add(ActionButton("Edit", () => EditItem(id), "NavButton"), 4);
            if (rows.Children.Count > 0)
                rows.Children.Add(Divider());
            rows.Children.Add(row);
        }
    }

    private string? ReadVaultSecret(string id) =>
        Records(profile.ReadVault(), "entries").FirstOrDefault(item => Field(item, "id") == id) is { } item
            ? VaultSecretValue(item) : null;
}
