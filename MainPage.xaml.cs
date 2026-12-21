using System.Text.Json.Nodes;
using ProdKeeper.Core;

namespace ProdKeeper;

public partial class MainPage : ContentPage
{
    private readonly EncryptedProfile profile;
    private readonly string? previousProfile;
    private string section = "Projects";
    private static readonly string[] VaultKinds = ["server", "db", "api", "env", "web", "other"];
    private static readonly string[] TaskStates = ["backlog", "todo", "doing", "done"];

    public MainPage(EncryptedProfile profile, string? previousProfile)
    {
        mouseNavigation = OnMouseNavigation;
        InitializeComponent();
        HidePlaceholderOnFocus(Password);
        HidePlaceholderOnFocus(ConfirmPassword);
        this.profile = profile;
        this.previousProfile = previousProfile;
        VaultKind.ItemsSource = new[] { "Server / SSH", "Database", "API key / token", "Environment variable", "Panel / website", "Other" };
        VaultKind.SelectedIndex = VaultKinds.Length - 1;
        ProjectPriorityInput.ItemsSource = new[] { "Low", "Normal", "High" };
        InitializeNotifications();
        ProjectOperationsPage.OperationCompleted += OnOperationCompleted;
        Refresh();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (profile.IsUnlocked && TaskPanel.IsVisible)
            RenderTasks();
    }

    private void Refresh()
    {
        var unlocked = profile.IsUnlocked;
        LockScreen.IsVisible = !unlocked;
        MainScroll.IsVisible = unlocked;
        WorkspaceShell.IsVisible = WorkspacePanel.IsVisible = unlocked;
        TopBar.IsVisible = unlocked;
        if (!unlocked)
        {
            visits.Clear();
            visitIndex = -1;
            UpdateNavigation();
        }
        if (unlocked)
            ApplyTheme((string?)profile.ReadProjects()["settings"]?["theme"]);
        var previousFound = previousProfile is not null && !profile.Exists;
        var setup = !profile.Exists && !previousFound;
        LoginTitle.Text = setup ? "Create master password" : "ProdKeeper";
        LoginHint.IsVisible = setup || previousFound;
        LoginHint.Text = setup ? "Use at least 8 characters. Keep this password safe."
            : "Enter your previous master password to import your profile.";
        OpenButton.Text = previousFound ? "Unlock and import" : setup ? "Create password and sign in" : "Unlock";
        ConfirmPassword.IsVisible = !profile.Exists && !previousFound;
        ImportButton.IsVisible = BrowsePrevious.IsVisible = !profile.Exists;
        TaskPanel.IsVisible = false;
        Projects.ItemsSource = unlocked ? Choices(profile.ReadProjects(), "projects", "name") : null;
        VaultEntries.ItemsSource = unlocked ? Choices(profile.ReadVault(), "entries", "label") : null;
        RefreshProjectCards();
        if (unlocked)
            CleanupOrphanDatabaseConfigs();
        if (unlocked)
            ShowSection("Projects");
        if (unlocked)
        {
            RestartHealthTimer();
            SyncAlerts(first: !alertsInitialized);
        }
        else
        {
            StopHealthTimer();
            currentAlerts = [];
            dismissedAlerts = [];
            UpdateAlertsButton();
        }
    }

    private void OnBackToProjects(object? sender, EventArgs e) => ShowSection("Projects");

    private void OnMenu(object? sender, EventArgs e)
    {
        if (!profile.IsUnlocked || DialogOverlay.IsVisible)
            return;
        ShowNavigationMenu();
    }

    private void ShowNavigationMenu()
    {
        var active = section == "Project" ? "Projects" : section;
        var options = new VerticalStackLayout { Spacing = 4 };
        foreach (var destination in new[] { "Projects", "Tasks", "History", "Reports", "Vault", "Settings" })
        {
            var selected = destination == active;
            var option = ActionButton(selected ? $"✓  {destination}" : destination, () =>
            {
                CloseDialog();
                if (profile.IsUnlocked && destination != section)
                    ShowSection(destination);
            }, selected ? "SelectedTab" : "NavButton");
            if (selected)
                SemanticProperties.SetDescription(option, $"{destination}, current section");
            options.Children.Add(option);
        }
        ShowSizedDialog("Menu", 340, options);
    }

    private sealed record Visit(string Section, string? ProjectId = null, string Tab = "tasks",
        string? Operation = null, string? Config = null, int Category = 0, bool ListMode = false);

    private readonly List<Visit> visits = [];
    private int visitIndex = -1;

    private void UpdateNavigation()
    {
        PreviousPage.IsEnabled = visitIndex > 0;
        NextPage.IsEnabled = visitIndex + 1 < visits.Count;
    }

    private void Remember(Visit visit)
    {
        if (visitIndex >= 0 && visits[visitIndex] == visit)
            return;
        visits.RemoveRange(visitIndex + 1, visits.Count - visitIndex - 1);
        visits.Add(visit);
        if (visits.Count > 100)
            visits.RemoveAt(0);
        visitIndex = visits.Count - 1;
        UpdateNavigation();
    }

    private void OnPreviousPage(object? sender, EventArgs e) => NavigateHistory(-1);
    private void OnNextPage(object? sender, EventArgs e) => NavigateHistory(1);

    private void NavigateHistory(int direction)
    {
        if (!profile.IsUnlocked || DialogOverlay.IsVisible)
            return;
        var index = visitIndex + direction;
        if (index < 0 || index >= visits.Count)
            return;
        var visit = visits[index];
        if (visit.ProjectId is not null)
        {
            if (Projects.ItemsSource is not List<Choice> choices ||
                choices.Find(item => item.Id == visit.ProjectId) is not { } choice)
                return;
            Projects.SelectedItem = choice;
            taskList = visit.ListMode;
        }
        visitIndex = index;
        ShowSection(visit.Section, visit);
        UpdateNavigation();
    }

    private void ShowSection(string destination, Visit? target = null)
    {
        SetSectionContent(null);
        projectTab = "tasks";
        var changed = section != destination;
        section = destination;
        Status.Text = "";
        _ = MainScroll.ScrollToAsync(0, 0, false);
        SectionTitle.Text = section switch
        {
            "Project" => (Projects.SelectedItem as Choice)?.Label,
            "History" => "Operation history",
            "Vault" => "Password vault",
            _ => section
        };
        BackToProjects.IsVisible = section == "Project";
        ProjectSelector.IsVisible = section == "Projects";
        ProjectCards.IsVisible = section == "Projects";
        Projects.IsVisible = false;
        ProjectsActions.IsVisible = section == "Projects";
        ProjectEditor.IsVisible = false;
        ProjectActions.IsVisible = section == "Project";
        TaskPanel.IsVisible = section is "Project" or "Tasks";
        if (!TaskPanel.IsVisible) TaskOverview.Children.Clear();
        if (section != "History") HistoryPanel.Children.Clear();
        if (section != "Settings") SettingsPanel.Children.Clear();
        if (section != "Vault") VaultRows.Children.Clear();
        if (section == "Project")
        {
            RenderProjectDetails();
            ShowProjectTab(target?.Tab ?? "tasks", target?.Operation, target?.Config);
        }
        if (section == "Reports")
            SetSectionContent(new ReportsPage(this, profile));
        if (section == "Projects")
            ProjectsActions.IsVisible = Projects.ItemsSource?.Count > 0;
        if (section == "Tasks")
            RenderTasks();
        HistoryPanel.IsVisible = section == "History";
        VaultPanel.IsVisible = section == "Vault" || section == "Project" && projectTab == "vault";
        SettingsPanel.IsVisible = section == "Settings";
        VaultEditor.IsVisible = false;
        if (section == "Vault")
            RenderVault();
        if (HistoryPanel.IsVisible)
            RenderHistory();
        if (SettingsPanel.IsVisible)
            RenderSettings(target?.Category ?? 0);
        if (section != "Project")
            Remember(target ?? new Visit(section));
        if (changed)
            WorkspaceStyle.Reveal(WorkspacePanel);
        if (profile.IsUnlocked)
            SyncAlerts();
    }

    private void ApplyTheme(string? theme)
    {
        if (Application.Current is App app)
            app.ApplyProfileTheme(theme);
        SyncNativeTheme();
    }

    private void SyncNativeTheme()
    {
        if (Handler?.PlatformView is Microsoft.UI.Xaml.FrameworkElement root)
            root.RequestedTheme = Application.Current?.UserAppTheme switch
            {
                AppTheme.Dark => Microsoft.UI.Xaml.ElementTheme.Dark,
                AppTheme.Light => Microsoft.UI.Xaml.ElementTheme.Light,
                _ => Microsoft.UI.Xaml.ElementTheme.Default
            };
    }

    private static List<Choice> Choices(JsonObject document, string collection, string label) =>
        (document[collection] as JsonArray ?? []).OfType<JsonObject>()
            .Select(item => new Choice((string?)item["id"] ?? "", (string?)item[label] ?? ""))
            .Where(item => item.Id.Length != 0)
            .ToList();

    private sealed record Choice(string Id, string Label)
    {
        public override string ToString() => Label;
    }

    private void OnLockScreenSizeChanged(object? sender, EventArgs e)
    {
        LockScreenContent.MinimumHeightRequest = Math.Max(0, LockScreen.Height - 40);
        LoginPanel.WidthRequest = Math.Clamp(LockScreen.Width - 40, 0, 406);
    }

    private static void HidePlaceholderOnFocus(Entry entry)
    {
        var placeholder = entry.Placeholder;
        entry.Focused += (_, _) => entry.Placeholder = string.Empty;
        entry.Unfocused += (_, _) => entry.Placeholder = placeholder;
    }

    private void OnPasswordCompleted(object? sender, EventArgs e)
    {
        if (ConfirmPassword.IsVisible)
            ConfirmPassword.Focus();
        else
            OnOpenProfile(sender, e);
    }

    private async void OnOpenProfile(object? sender, EventArgs e)
    {
        await OpenAsync(async password =>
        {
            if (profile.Exists)
                await Task.Run(() => profile.Unlock(password));
            else if (previousProfile is not null)
                await Task.Run(() => profile.ImportPrevious(previousProfile, password));
            else
            {
                if (password != ConfirmPassword.Text)
                    throw new ArgumentException("The master passwords must match.");
                await Task.Run(() => profile.Create(password));
            }
        });
    }

    private async void OnImport(object? sender, EventArgs e)
    {
        await OpenAsync(async password =>
        {
            var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Choose an encrypted ProdKeeper backup" });
            if (file is null)
                return;
            using var stream = await file.OpenReadAsync();
            await Task.Run(() => profile.Import(stream, password));
        });
    }

    private async void OnBrowsePrevious(object? sender, EventArgs e)
    {
        await OpenAsync(async password =>
        {
            var directory = await PickPreviousAsync();
            if (directory is not null)
                await Task.Run(() => profile.ImportPrevious(directory, password));
        });
    }

    private async Task<string?> PickPreviousAsync()
    {
        var file = await FilePicker.Default.PickAsync(new PickOptions { PickerTitle = "Choose security.json from the previous profile folder" });
        if (file is null)
            return null;
        if (!string.Equals(file.FileName, "security.json", StringComparison.OrdinalIgnoreCase) || !Path.IsPathFullyQualified(file.FullPath))
            throw new InvalidOperationException("Choose the previous profile's security.json file.");
        return Path.GetDirectoryName(file.FullPath);
    }

    private async void OnRestorePrevious(object? sender, EventArgs e)
    {
        if (!profile.IsUnlocked || !await DisplayAlertAsync("Import previous profile",
                "Replace the open profile with your previous data? ProdKeeper will save an encrypted copy of the current profile first.",
                "Continue", "Cancel"))
            return;

        try
        {
            var directory = previousProfile ?? await PickPreviousAsync();
            if (directory is null)
                return;
            var password = new Entry { Placeholder = "Previous master password", IsPassword = true };
            var message = new Label();
            var load = new Button { Text = "Import previous profile" };
            var page = new ContentPage
            {
                Title = "Import previous profile",
                Content = new VerticalStackLayout { Padding = 24, Spacing = 12, Children = { password, load, message } }
            };
            load.Clicked += async (_, _) =>
            {
                load.IsEnabled = false;
                try
                {
                    profile.ImportPrevious(directory, password.Text ?? "", preserveCurrent: true);
                    await Navigation.PopAsync();
                    Refresh();
                    Status.Text = "Previous profile imported. An encrypted copy of the current profile is in the app data folder.";
                }
                catch (Exception error) { message.Text = error.Message; }
                finally
                {
                    password.Text = "";
                    load.IsEnabled = true;
                }
            };
            await Navigation.PushAsync(page);
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private async Task OpenAsync(Func<string, Task> action)
    {
        if (!LoginPanel.IsEnabled)
            return;
        LoginPanel.IsEnabled = false;
        LoginStatus.IsVisible = false;
        try
        {
            var password = Password.Text ?? "";
            if (password.Length == 0)
                throw new ArgumentException("Enter the master password.");
            await action(password);
            Refresh();
        }
        catch (Exception error)
        {
            LoginStatus.Text = error.Message;
            LoginStatus.IsVisible = true;
        }
        finally
        {
            Password.Text = ConfirmPassword.Text = "";
            LoginPanel.IsEnabled = true;
        }
    }

    private void OnLock(object? sender, EventArgs e)
    {
        StopHealthTimer();
        CloseDialog();
        foreach (var command in runningCommands.Values)
            command.Console.Deactivate();
        SetSectionContent(null);
        repositorySummary.Clear();
        TaskOverview.Children.Clear();
        editingProject = null;
        ParentProject.ItemsSource = null;
        projectNavigation = null;
        ProjectActions.Content = null;
        HistoryPanel.Children.Clear();
        SettingsPanel.Children.Clear();
        VaultRows.Children.Clear();
        profile.Dispose();
        Refresh();
        ProjectName.Text = Repository.Text = VaultLabel.Text = VaultSecret.Text = Status.Text = "";
    }

    private static JsonObject? Find(JsonObject document, string field, object? selected) =>
        selected is Choice choice && document[field] is JsonArray array
            ? array.OfType<JsonObject>().FirstOrDefault(item => (string?)item["id"] == choice.Id)
            : null;

    private void OnProjectSelected(object? sender, EventArgs e)
    {
        if (!profile.IsUnlocked)
            return;
        FillProjectFields(Find(profile.ReadProjects(), "projects", Projects.SelectedItem));
    }

    private void FillProjectFields(JsonObject? item)
    {
        ProjectName.Text = (string?)item?["name"] ?? "";
        ProjectPriorityInput.SelectedIndex = item is null ? 1 : ProjectPriority(item);
        Repository.Text = (string?)item?["repoPath"] ?? "";
    }

    private void OnVaultSelected(object? sender, EventArgs e)
    {
        VaultLabel.Text = (VaultEntries.SelectedItem as Choice)?.Label ?? "";
        var selected = profile.IsUnlocked ? Find(profile.ReadVault(), "entries", VaultEntries.SelectedItem) : null;
        var kind = Array.IndexOf(VaultKinds, (string?)selected?["kind"]);
        VaultKind.SelectedIndex = kind < 0 ? VaultKinds.Length - 1 : kind;
        VaultSecret.Text = "";
        VaultSecret.IsPassword = true;
        VaultSecret.Placeholder = !string.IsNullOrEmpty((string?)selected?["secret"]) ? "Leave blank to keep stored secret" : "Secret";
        VaultUser.Text = (string?)selected?["username"] ?? "";
        VaultUrl.Text = (string?)selected?["url"] ?? "";
        VaultVariable.Text = (string?)selected?["envName"] ?? "";
    }

    private Choice? editingProject;

    private void OnNewProject(object? sender, EventArgs e) => OpenProjectEditor(null, "");
    private void OnNewVault(object? sender, EventArgs e)
    {
        VaultEntries.SelectedIndex = -1;
        VaultLabel.Text = VaultSecret.Text = "";
        VaultKind.SelectedIndex = 0;
        ShowVaultEditor("New vault item");
    }

    private void ShowProjectEditor() => OpenProjectEditor(Projects.SelectedItem as Choice, "");

    private void OpenProjectEditor(Choice? target, string defaultParent)
    {
        editingProject = target;
        var data = profile.ReadProjects();
        var item = Find(data, "projects", target);
        var tree = new ProjectHierarchy(Records(data, "projects"));
        var parents = Choices(data, "projects", "name")
            .Where(p => tree.CanParent(target?.Id ?? "", p.Id))
            .Select(p => new Choice(p.Id, tree.Path(p.Id)))
            .OrderBy(p => p.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
        parents.Insert(0, new Choice("", "No parent (top level)"));
        var parent = item is null ? defaultParent : ProjectHierarchy.Parent(item);
        ParentProject.ItemsSource = parents;
        ParentProject.SelectedItem = parents.Find(p => p.Id == parent) ?? parents[0];
        FillProjectFields(item);
        WorkspacePanel.Children.Remove(ProjectEditor);
        ProjectEditor.IsVisible = true;
        ProjectEditMessage.Text = "";
        ShowDialog(target is not null ? "Edit project" : defaultParent.Length > 0 ? "New subproject" : "New project", ProjectEditor);
        ProjectName.Focus();
    }

    private void ShowVaultEditor(string heading)
    {
        OnVaultSelected(null, EventArgs.Empty);
        if (VaultEntries.SelectedItem is null)
            VaultKind.SelectedIndex = 0;
        var choices = Choices(profile.ReadProjects(), "projects", "name");
        choices.Insert(0, new Choice("", "Global"));
        var current = Find(profile.ReadVault(), "entries", VaultEntries.SelectedItem);
        var owner = (string?)current?["projectId"] ?? (section == "Project" ? (Projects.SelectedItem as Choice)?.Id : "");
        VaultOwner.ItemsSource = choices;
        VaultOwner.SelectedItem = choices.Find(choice => choice.Id == owner) ?? choices[0];
        VaultDeleteButton.IsVisible = current is not null;
        VaultPanel.Children.Remove(VaultEditor);
        VaultEditor.IsVisible = true;
        VaultEditMessage.Text = "";
        ShowDialog(heading, VaultEditor);
        VaultLabel.Focus();
    }

    private void OnToggleVaultSecret(object? sender, EventArgs e) => VaultSecret.IsPassword = !VaultSecret.IsPassword;

    private void OnCancelDialog(object? sender, EventArgs e) => CloseDialog();

    private async void OnBrowseRepository(object? sender, EventArgs e)
    {
        try
        {
            if (Window?.Handler?.PlatformView is not Microsoft.UI.Xaml.Window window)
                return;
            var picker = new Windows.Storage.Pickers.FolderPicker();
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
            if (await picker.PickSingleFolderAsync() is { } folder)
                Repository.Text = folder.Path;
        }
        catch (Exception error) { ProjectEditMessage.Text = error.Message; }
    }

    private void OnSaveProject(object? sender, EventArgs e) => SaveEntry(
        Projects, profile.ReadProjects, profile.SaveProjects, "projects", "name", ProjectName.Text,
        item =>
        {
            item["repoPath"] = Repository.Text?.Trim() ?? "";
            item["priority"] = Math.Max(0, ProjectPriorityInput.SelectedIndex);
        });

    private void OnSaveVault(object? sender, EventArgs e) => SaveEntry(
        VaultEntries, profile.ReadVault, profile.SaveVault, "entries", "label", VaultLabel.Text,
        item =>
        {
            item["kind"] = VaultKind.SelectedIndex < 0 ? "other" : VaultKinds[VaultKind.SelectedIndex];
            item["projectId"] = (VaultOwner.SelectedItem as Choice)?.Id ?? "";
            item["username"] = VaultUser.Text?.Trim() ?? "";
            item["url"] = VaultUrl.Text?.Trim() ?? "";
            item["envName"] = VaultVariable.Text?.Trim() ?? "";
            item["createdAt"] ??= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (!string.IsNullOrEmpty(VaultSecret.Text))
                item["secret"] = VaultSecret.Text;
            item["updatedAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        });

    private void SaveEntry(Picker picker, Func<JsonObject> read, Action<JsonObject> save,
        string field, string label, string? title, Action<JsonObject> update)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(title))
                throw new ArgumentException("Enter a name.");
            var document = read();
            var items = (JsonArray)(document[field] ??= new JsonArray());
            var item = Find(document, field, picker == Projects ? editingProject : picker.SelectedItem);
            if (item is null)
            {
                item = new JsonObject { ["id"] = Guid.NewGuid().ToString() };
                items.Add(item);
            }

            item[label] = title.Trim();
            update(item);
            if (picker == Projects)
            {
                if (ParentProject.SelectedItem is not Choice parent)
                    throw new InvalidOperationException("Select a parent or choose top level.");
                new ProjectHierarchy(Records(document, "projects")).SetParent(item, parent.Id);
            }
            save(document);
            var choices = Choices(document, field, label);
            picker.ItemsSource = choices;
            if (picker == Projects)
                RefreshProjectCards();
            picker.SelectedItem = choices.Find(choice => choice.Id == (string?)item["id"]);
            CloseDialog();
            if (picker == Projects)
                ShowSection("Project");
            if (picker == VaultEntries)
            {
                RenderVault();
            }
            Status.Text = "Saved.";
        }
        catch (Exception error)
        {
            (picker == Projects ? ProjectEditMessage : VaultEditMessage).Text = error.Message;
        }
    }

    private async void OnDeleteVault(object? sender, EventArgs e)
    {
        if (VaultEntries.SelectedItem is not Choice choice ||
            !await DisplayAlertAsync("Delete vault entry", $"Delete {choice.Label}?", "Delete", "Cancel"))
            return;

        try
        {
            var document = profile.ReadVault();
            if (Find(document, "entries", choice) is not { } item)
                return;
            var kind = (string?)item["kind"] ?? "";
            document["entries"]!.AsArray().Remove(item);
            profile.SaveVault(document);
            VaultEntries.ItemsSource = Choices(document, "entries", "label");
            if (profile.IsUnlocked && kind == "db")
                RemoveDatabaseConfigurations(choice.Id);
            CloseDialog();
            RenderVault();
            Status.Text = "Deleted.";
        }
        catch (Exception error) { VaultEditMessage.Text = error.Message; }
    }

    private void CleanupOrphanDatabaseConfigs()
    {
        try
        {
            var valid = (profile.ReadVault()["entries"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(entry => Field(entry, "kind") == "db" && Field(entry, "secret").Length > 0)
                .Select(entry => Field(entry, "id")).ToHashSet();
            var data = profile.ReadProjects();
            var changed = false;
            foreach (var project in Records(data, "projects"))
            {
                var removedBackups = new HashSet<string>();
                if (project["backups"] is JsonArray backups)
                {
                    foreach (var backup in backups.OfType<JsonObject>()
                        .Where(entry => Field(entry, "type") == "database" && !valid.Contains(Field(entry, "dbId"))).ToArray())
                    {
                        removedBackups.Add(Field(backup, "id"));
                        backups.Remove(backup);
                        changed = true;
                    }
                }
                var removedOps = new HashSet<string>();
                if (project["ops"] is JsonArray ops)
                {
                    foreach (var op in ops.OfType<JsonObject>()
                        .Where(entry => Field(entry, "type") == "db" && Field(entry, "dbId").Length > 0 && !valid.Contains(Field(entry, "dbId"))).ToArray())
                    {
                        removedOps.Add(Field(op, "id"));
                        ops.Remove(op);
                        changed = true;
                    }
                }
                foreach (var deploy in Records(project, "deploys"))
                {
                    if (removedBackups.Contains(Field(deploy, "backupId")))
                    {
                        deploy["backupId"] = "";
                        changed = true;
                    }
                    if (removedOps.Contains(Field(deploy, "dbUpdateId")))
                    {
                        deploy["dbUpdateId"] = "";
                        changed = true;
                    }
                }
            }
            if (changed)
                profile.SaveProjects(data);
        }
        catch { }
    }

    private void RemoveDatabaseConfigurations(string databaseId)
    {
        try
        {
            var data = profile.ReadProjects();
            var changed = false;
            foreach (var project in Records(data, "projects"))
            {
                var removedBackups = new HashSet<string>();
                if (project["backups"] is JsonArray backups)
                {
                    foreach (var backup in backups.OfType<JsonObject>()
                        .Where(entry => Field(entry, "type") == "database" && Field(entry, "dbId") == databaseId).ToArray())
                    {
                        removedBackups.Add(Field(backup, "id"));
                        backups.Remove(backup);
                        changed = true;
                    }
                }
                var removedOps = new HashSet<string>();
                if (project["ops"] is JsonArray ops)
                {
                    foreach (var op in ops.OfType<JsonObject>()
                        .Where(entry => Field(entry, "type") == "db" && Field(entry, "dbId") == databaseId).ToArray())
                    {
                        removedOps.Add(Field(op, "id"));
                        ops.Remove(op);
                        changed = true;
                    }
                }
                foreach (var deploy in Records(project, "deploys"))
                {
                    if (removedBackups.Contains(Field(deploy, "backupId")))
                    {
                        deploy["backupId"] = "";
                        changed = true;
                    }
                    if (removedOps.Contains(Field(deploy, "dbUpdateId")))
                    {
                        deploy["dbUpdateId"] = "";
                        changed = true;
                    }
                }
            }
            if (changed)
                profile.SaveProjects(data);
            if (section == "Project")
                ShowProjectTab(projectTab);
            SyncAlerts();
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private async void OnExport(object? sender, EventArgs e)
    {
        var path = await DisplayPromptAsync("Export encrypted backup", "Enter the full destination path for the .pkbak file.");
        if (string.IsNullOrWhiteSpace(path))
            return;
        try
        {
            if (!Path.IsPathFullyQualified(path) || !Path.GetExtension(path).Equals(".pkbak", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Enter a full path ending in .pkbak.");
            profile.Export(path);
            Status.Text = "Encrypted backup exported.";
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private async void OnPasswordSettings(object? sender, EventArgs e)
    {
        var current = new Entry { Placeholder = "Current master password", IsPassword = true };
        var replacement = new Entry { Placeholder = "New master password", IsPassword = true };
        var confirmation = new Entry { Placeholder = "Confirm new master password", IsPassword = true };
        var message = new Label();
        var change = new Button { Text = "Change password" };
        var form = new VerticalStackLayout
        {
            Padding = 24, Spacing = 12,
            Children = { current, replacement, confirmation, change, message }
        };
        change.Clicked += (_, _) =>
        {
            try
            {
                if (replacement.Text != confirmation.Text)
                    throw new ArgumentException("The new passwords must match.");
                profile.ChangePassword(current.Text ?? "", replacement.Text ?? "");
                message.Text = "Master password changed.";
            }
            catch (Exception error) { message.Text = error.Message; }
            finally { current.Text = replacement.Text = confirmation.Text = ""; }
        };
        await Navigation.PushAsync(new ContentPage { Title = "Master password", Content = form });
    }

}
