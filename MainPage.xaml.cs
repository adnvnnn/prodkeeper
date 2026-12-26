using System.Text.Json.Nodes;
using ProdKeeper.Core;
using static ProdKeeper.WorkspaceStyle;

namespace ProdKeeper;

public partial class MainPage : ContentPage
{
    private readonly EncryptedProfile profile;
    private readonly string? previousProfile;
    private string section = "Projects";
    private static readonly string[] VaultKinds = ["server", "db", "api", "web", "template", "other"];
    private static readonly string[] TaskStates = ["backlog", "todo", "doing", "done"];

    public MainPage(EncryptedProfile profile, string? previousProfile)
    {
        mouseNavigation = OnMouseNavigation;
        InitializeComponent();
        ConfigureDialogFocus();
        AddPasswordEye(PasswordRow, Password);
        AddPasswordEye(ConfirmPasswordRow, ConfirmPassword);
        AddPasswordEye(VaultSecretRow, VaultSecret);
        foreach (var item in TopBar.Children.OfType<View>())
            WorkspaceStyle.AlignToolbar(item);
        this.profile = profile;
        BuildNavigation();
        this.previousProfile = previousProfile;
        VaultKind.ItemsSource = new[] { "Server / SSH", "Database", "API key / token", "Panel / website", "Template", "Other" };
        VaultKind.SelectedIndexChanged += (_, _) => UpdateVaultFields();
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
        AlertMenuLayer.IsVisible = false;
        if (!unlocked)
        {
            visits.Clear();
            visitIndex = -1;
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
        ConfirmPasswordRow.IsVisible = !profile.Exists && !previousFound;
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

    private void BuildNavigation()
    {
        foreach (var destination in new[] { "Projects", "Tasks", "History", "Reports", "Vault", "Settings" })
        {
            var link = ActionButton(destination, () =>
            {
                if (profile.IsUnlocked && !DialogOverlay.IsVisible)
                    NavigateToSection(destination);
            }, "NavButton");
            link.Margin = new Thickness(0, 2, 8, 2);
            FlexLayout.SetShrink(link, 0);
            SectionLinks.Children.Add(link);
        }
    }

    private void UpdateSectionLinks()
    {
        var active = section == "Project" ? "Projects" : section;
        foreach (var link in SectionLinks.Children.OfType<Button>())
        {
            var selected = link.Text == active;
            link.Style = WorkspaceStyle.Get(selected ? "SelectedTab" : "NavButton");
            SemanticProperties.SetDescription(link, selected ? $"{active}, current section" : link.Text);
        }
    }

    private sealed record Visit(string Section, string? ProjectId = null, string Tab = "overview",
        string? Operation = null, string? Config = null, bool ListMode = false);

    private readonly List<Visit> visits = [];
    private int visitIndex = -1;

    private void Remember(Visit visit)
    {
        if (visitIndex >= 0 && visits[visitIndex] == visit)
            return;
        visits.RemoveRange(visitIndex + 1, visits.Count - visitIndex - 1);
        visits.Add(visit);
        if (visits.Count > 100)
            visits.RemoveAt(0);
        visitIndex = visits.Count - 1;
    }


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
    }

    private ReportsPage? reports;
    private (long Revision, DateTime Day) reportKey;

    private void ShowSection(string destination, Visit? target = null, JsonObject? data = null,
        ActivityReport.Report? report = null)
    {
        CancelPendingView();
        SetSectionContent(null);
        projectTab = "overview";
        section = destination;
        _ = MainScroll.ScrollToAsync(0, 0, false);
        SectionTitle.Text = section switch
        {
            "Project" => "Projects",
            "History" => "Operation history",
            "Vault" => "Password vault",
            _ => section
        };
        UpdateSectionLinks();
        ProjectSelector.IsVisible = section == "Projects";
        ProjectCards.IsVisible = section == "Projects";
        Projects.IsVisible = false;
        ProjectEditor.IsVisible = false;
        EditProjectButton.IsVisible = false;
        NewVaultItem.IsVisible = section == "Vault";
        ProjectsLink.IsVisible = section == "Project";
        TaskPanel.IsVisible = section == "Tasks";
        if (section != "Vault") VaultRows.Children.Clear();
        if (section == "Project")
        {
            data ??= profile.ReadProjects();
            RenderProjectDetails(data);
            ShowProjectTab(target?.Tab ?? "overview", target?.Operation, target?.Config, data);
        }
        if (section == "Reports")
        {
            var key = (profile.Revision, DateTime.Today);
            if (reports is null || reportKey != key)
            {
                reports = new ReportsPage(this, profile, data, report);
                reportKey = key;
            }
            SetSectionContent(reports);
        }
        ProjectsActions.IsVisible = section == "Projects" && Projects.ItemsSource?.Count > 0;
        if (section == "Tasks")
            RenderTasks(data);
        HistoryPanel.IsVisible = section == "History";
        VaultPanel.IsVisible = section == "Vault" || section == "Project" && projectTab == "vault";
        SettingsPanel.IsVisible = section == "Settings";
        VaultEditor.IsVisible = false;
        if (section == "Vault")
            RenderVault(data);
        if (HistoryPanel.IsVisible)
            RenderHistory(data);
        if (SettingsPanel.IsVisible)
            RenderSettings(data);
        if (section != "Project")
            Remember(target ?? new Visit(section));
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

    private void OnPasswordCompleted(object? sender, EventArgs e)
    {
        if (ConfirmPasswordRow.IsVisible)
            ConfirmPassword.Focus();
        else
            OnOpenProfile(sender, e);
    }

    private async void OnOpenProfile(object? sender, EventArgs e)
    {
        await OpenAsync(async password =>
        {
            if (profile.Exists)
            {
                var result = await Task.Run(() => profile.Unlock(password));
                if (result == EncryptedProfile.UnlockResult.Success)
                    return;
                FieldError(Password, result switch
                {
                    EncryptedProfile.UnlockResult.RateLimited => "Too many attempts. Wait and try again.",
                    EncryptedProfile.UnlockResult.DamagedData => "Data is damaged. Try a backup.",
                    _ => "Wrong password. Check Caps Lock and try again."
                });
            }
            else if (previousProfile is not null)
                await Task.Run(() => profile.ImportPrevious(previousProfile, password));
            else
            {
                if (password != ConfirmPassword.Text)
                {
                    ConfirmPassword.Text = "";
                    FieldError(ConfirmPassword, "Passwords do not match.");
                    return;
                }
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
        if (!profile.IsUnlocked || !await ShowAlertAsync("Import previous profile",
                "Replace the open profile with your previous data? ProdKeeper will save an encrypted copy of the current profile first.",
                "Continue", "Cancel"))
            return;

        try
        {
            var directory = previousProfile ?? await PickPreviousAsync();
            if (directory is null)
                return;
            var password = new Entry { IsPassword = true };
            var load = new Button { Text = "Import previous profile" };
            var page = new ContentPage
            {
                Title = "Import previous profile",
                Content = new VerticalStackLayout { Padding = 24, Spacing = 12, Children = { PasswordField(password, "Previous master password"), load } }
            };
            load.Clicked += async (_, _) =>
            {
                load.IsEnabled = false;
                try
                {
                    profile.ImportPrevious(directory, password.Text ?? "", preserveCurrent: true);
                    await Navigation.PopAsync();
                    Refresh();
                }
                catch (Exception error)
                {
                    password.Text = "";
                    FieldError(password, error.Message);
                }
                finally
                {
                    password.Text = "";
                    load.IsEnabled = true;
                }
            };
            await Navigation.PushAsync(page);
        }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
    }

    private async Task OpenAsync(Func<string, Task> action)
    {
        if (!LoginPanel.IsEnabled)
            return;
        LoginPanel.IsEnabled = false;
        LoginStatus.Text = "";
        ClearFieldError(Password);
        ClearFieldError(ConfirmPassword);
        try
        {
            var password = Password.Text ?? "";
            if (password.Length == 0)
                throw new ArgumentException("Enter the master password.");
            await action(password);
            if (profile.IsUnlocked)
                Refresh();
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine(error);
            if (error is ArgumentException)
                FieldError(Password, error.Message);
            else if (error is System.Security.Cryptography.AuthenticationTagMismatchException)
                FieldError(Password, "Incorrect master password.");
            else
                LoginStatus.Text = "Could not open the profile.";
        }
        finally
        {
            Password.IsPassword = ConfirmPassword.IsPassword = true;
            if (profile.IsUnlocked)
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
        ++historyGeneration;
        reports = null;
        TaskOverview.Children.Clear();
        editingProject = null;
        ParentProject.ItemsSource = null;

        HistoryPanel.Children.Clear();
        SettingsPanel.Children.Clear();
        VaultRows.Children.Clear();
        profile.Dispose();
        Refresh();
        ProjectName.Text = Repository.Text = VaultLabel.Text = VaultSecret.Text = "";
    }

    private static JsonObject? Find(JsonObject document, string field, object? selected) =>
        selected is Choice choice && document[field] is JsonArray array
            ? array.OfType<JsonObject>().FirstOrDefault(item => (string?)item["id"] == choice.Id)
            : null;

    private void FillProjectFields(JsonObject? item)
    {
        ProjectName.Text = (string?)item?["name"] ?? "";
        ProjectPriorityInput.SelectedIndex = item is null ? 1 : ProjectPriority(item);
        Repository.Text = (string?)item?["repoPath"] ?? "";
    }

    private void FillVaultFields(JsonObject? selected)
    {
        VaultLabel.Text = (VaultEntries.SelectedItem as Choice)?.Label ?? "";
        var kind = Array.IndexOf(VaultKinds, (string?)selected?["kind"]);
        VaultKind.SelectedIndex = kind < 0 ? VaultKinds.Length - 1 : kind;
        VaultSecret.Text = "";
        VaultSecret.IsPassword = true;
        UpdateVaultFields();
        VaultUser.Text = (string?)selected?["username"] ?? "";
        VaultUrl.Text = (string?)selected?["url"] ?? "";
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
    private void OnEditProject(object? sender, EventArgs e) => ShowProjectEditor();

    private void OpenProjectEditor(Choice? target, string defaultParent) =>
        LoadView("Project editor", data => BuildProjectEditor(target, defaultParent, data));

    private void BuildProjectEditor(Choice? target, string defaultParent, JsonObject data)
    {
        editingProject = target;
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
        ProjectDeleteButton.IsVisible = item is not null;
        WorkspacePanel.Children.Remove(ProjectEditor);
        ProjectEditor.IsVisible = true;
        ProjectEditMessage.Text = "";
        ShowDialog(target is not null ? "Edit project" : defaultParent.Length > 0 ? "New subproject" : "New project", ProjectEditor);
        FocusDialogField(ProjectName);
    }

    private async void OnDeleteProject(object? sender, EventArgs e)
    {
        if (editingProject is not { } target || !profile.IsUnlocked)
            return;
        try
        {
            var prompt = $"Delete “{target.Label}” and its tasks, sprints and settings? This cannot be undone. " +
                "Subprojects move up one level. Local files, operation history and vault entries are kept.";
            if (!await ShowAlertAsync("Delete project", prompt, "Delete", "Cancel") ||
                !profile.IsUnlocked || editingProject != target || !DialogOverlay.IsVisible)
                return;

            if (runningCommands.Keys.Any(key => key.Project == target.Id))
                throw new InvalidOperationException("Stop running project commands before deleting this project.");
            var data = profile.ReadProjects();
            var project = Find(data, "projects", target) ?? throw new InvalidOperationException("Project no longer exists.");
            var projects = data["projects"]!.AsArray();
            var tree = new ProjectHierarchy(projects.OfType<JsonObject>());
            var parent = ProjectHierarchy.Parent(project);
            foreach (var child in projects.OfType<JsonObject>().Where(p => ProjectHierarchy.Parent(p) == target.Id))
                tree.SetParent(child, parent);
            projects.Remove(project);
            profile.SaveProjects(data);

            CloseDialog();
            editingProject = null;
            expandedProjects.Remove(target.Id);
            visitIndex -= visits.Take(visitIndex + 1).Count(v => v.ProjectId == target.Id);
            visits.RemoveAll(v => v.ProjectId == target.Id);
            Projects.ItemsSource = Choices(data, "projects", "name");
            RefreshProjectCards();
            ShowSection("Projects");
            ShowToast("Project deleted.");
        }
        catch (Exception error)
        {
            ProjectEditMessage.Text = error.Message;
            ShowToast("Could not delete project.", "fail");
        }
    }

    private void ShowVaultEditor(string heading) =>
        LoadView("Vault editor", data => BuildVaultEditor(heading, data));

    private void BuildVaultEditor(string heading, JsonObject data)
    {
        var vault = profile.ReadVault();
        var current = VaultEntries.SelectedItem is null ? null : Find(vault, "entries", VaultEntries.SelectedItem);
        FillVaultFields(current);
        if (current is null)
            VaultKind.SelectedIndex = 0;
        var choices = Choices(data, "projects", "name");
        choices.Insert(0, new Choice("", "Global"));
        var owner = (string?)current?["projectId"] ?? (section == "Project" ? (Projects.SelectedItem as Choice)?.Id : "");
        if (!string.IsNullOrEmpty(owner) && !choices.Any(choice => choice.Id == owner))
            choices.Add(new Choice(owner, "Deleted project"));
        VaultOwner.ItemsSource = choices;
        VaultOwner.SelectedItem = choices.Find(choice => choice.Id == owner) ?? choices[0];
        VaultSecret.IsPassword = true;
        VaultSecret.Text = (string?)current?["secret"] ?? "";
        VaultEditMessage.Text = "";
        FillTemplateFields(current, vault);
        VaultDeleteButton.IsVisible = current is not null;
        VaultPanel.Children.Remove(VaultEditor);
        VaultEditor.IsVisible = true;
        ShowDialog(heading, VaultEditor);
        FocusDialogField(VaultLabel);
    }

    private static View PasswordField(Entry entry, string title)
    {
        var row = new Grid();
        row.Add(entry);
        AddPasswordEye(row, entry);
        return WorkspaceStyle.Field(row, title);
    }

    private static void AddPasswordEye(Grid row, Entry entry)
    {
        var eye = new Button
        {
            FontFamily = "Segoe MDL2 Assets", FontSize = 15,
            HorizontalOptions = LayoutOptions.End, VerticalOptions = LayoutOptions.Center,
            WidthRequest = 32, HeightRequest = 30, Margin = new Thickness(0, 0, 3, 0),
            MinimumWidthRequest = 0, MinimumHeightRequest = 0, Padding = 0,
            BorderWidth = 0, BackgroundColor = Colors.Transparent, Opacity = 0.7
        };
        void UpdateEye()
        {
            eye.Text = entry.IsPassword ? "\uE890" : "\uED1A";
            var action = entry.IsPassword ? "Show password" : "Hide password";
            SemanticProperties.SetDescription(eye, action);
            ToolTipProperties.SetText(eye, action);
        }
        eye.Clicked += (_, _) => entry.IsPassword = !entry.IsPassword;
        entry.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(Entry.IsPassword))
                UpdateEye();
        };
        UpdateEye();
        entry.HandlerChanged += (_, _) =>
        {
            if (entry.Handler?.PlatformView is Microsoft.UI.Xaml.Controls.Control input)
            {
                input.Padding = new Microsoft.UI.Xaml.Thickness(12, 7, 36, 7);
            }
        };
        row.Add(eye);
    }

    private void OnCancelDialog(object? sender, EventArgs e) => DismissDialog();

    private void OnConfirmDialog(object? sender, EventArgs e) => finishConfirmation?.Invoke(true);

    private async void OnBrowseRepository(object? sender, EventArgs e)
    {
        try
        {
            if (await PickFolderAsync() is { } folder)
                Repository.Text = folder;
        }
        catch (Exception error) { FieldError(Repository, error.Message); }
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
            var changedKind = Field(item, "kind") != SelectedVaultKind;
            var fields = VaultFields(SelectedVaultKind);
            item["kind"] = SelectedVaultKind;
            item["projectId"] = (VaultOwner.SelectedItem as Choice)?.Id ?? "";
            SaveTemplateFields(item);
            if (fields.User != null) item["username"] = VaultUser.Text?.Trim() ?? "";
            else if (changedKind) item.Remove("username");
            if (fields.Address != null) item["url"] = VaultUrl.Text?.Trim() ?? "";
            else if (changedKind) item.Remove("url");
            if ((string?)item["kind"] != "db")
                item.Remove("envName");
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
            (picker == Projects ? ProjectEditMessage : VaultEditMessage).Text = "";
            if (string.IsNullOrWhiteSpace(title))
            {
                FieldError(picker == Projects ? ProjectName : VaultLabel, "Enter a name.");
                return;
            }
            var document = read();
            var items = (JsonArray)(document[field] ??= new JsonArray());
            var item = Find(document, field, picker == Projects ? editingProject : picker.SelectedItem);
            var creating = item is null;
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
                {
                    FieldError(ParentProject, "Select a parent or choose top level.");
                    return;
                }
                var tree = new ProjectHierarchy(Records(document, "projects"));
                if (!tree.CanParent(Field(item, "id"), parent.Id))
                {
                    FieldError(ParentProject, "Choose a parent outside this project's own branch.");
                    return;
                }
                tree.SetParent(item, parent.Id);
                if (parent.Id.Length > 0)
                    expandedProjects.Add(parent.Id);
            }
            save(document);
            if (picker == Projects)
                ShowToast(creating ? "Project added." : "Project updated.");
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
        }
        catch (Exception error)
        {
            (picker == Projects ? ProjectEditMessage : VaultEditMessage).Text = error.Message;
            if (picker == Projects)
                ShowToast("Could not save project.", "fail");
        }
    }

    private async void OnDeleteVault(object? sender, EventArgs e)
    {
        if (VaultEntries.SelectedItem is not Choice choice ||
            !await ShowAlertAsync("Delete vault entry", $"Delete {choice.Label}?", "Delete", "Cancel"))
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
        catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
    }

    private async Task<string?> PickFolderAsync()
    {
        if (Window?.Handler?.PlatformView is not Microsoft.UI.Xaml.Window window)
            return null;
        var picker = new Windows.Storage.Pickers.FolderPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    private async void OnExport(object? sender, EventArgs e)
    {
        try
        {
            var folder = await PickFolderAsync();
            if (string.IsNullOrWhiteSpace(folder))
                return;
            var path = Path.Combine(folder, $"ProdKeeper-{DateTime.Now:yyyyMMdd-HHmmss}.pkbak");
            profile.Export(path);
        }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
    }

    private void ShowPasswordSettings()
    {
        var current = new Entry { IsPassword = true };
        var replacement = new Entry { IsPassword = true };
        var confirmation = new Entry { IsPassword = true };
        var message = new Label { Text = "", Style = WorkspaceStyle.Get("DialogMessage") };
        var change = new Button { Text = "Change password", Style = WorkspaceStyle.Get("DialogPrimary") };
        var footer = new HorizontalStackLayout
        {
            HorizontalOptions = LayoutOptions.End, Margin = new Thickness(0, 8, 0, 0), Spacing = 8,
            Children = { ActionButton("Cancel", CloseDialog, "NavButton"), change }
        };
        change.Clicked += (_, _) =>
        {
            message.Text = "";
            var oldPassword = current.Text ?? "";
            var newPassword = replacement.Text ?? "";
            var matches = newPassword == confirmation.Text;
            current.Text = replacement.Text = confirmation.Text = "";
            if (oldPassword.Length == 0) FieldError(current, "Enter the current master password.");
            if (newPassword.Length < 8) FieldError(replacement, "Use at least eight characters.");
            if (!matches) FieldError(confirmation, "The new passwords must match.");
            if (oldPassword.Length == 0 || newPassword.Length < 8 || !matches)
                return;
            try
            {
                profile.ChangePassword(oldPassword, newPassword);
                CloseDialog();
                ShowToast("Master password changed.");
            }
            catch (System.Security.Cryptography.AuthenticationTagMismatchException)
            {
                FieldError(current, "Incorrect current master password.");
            }
            catch (Exception error) { message.Text = error.Message; }
        };
        ShowDialog("Change master password", 480,
            PasswordField(current, "Current master password"),
            PasswordField(replacement, "New master password"),
            PasswordField(confirmation, "Confirm new master password"),
            message, footer);
        FocusDialogField(current);
    }

}
