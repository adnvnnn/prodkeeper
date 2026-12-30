using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Maui.Layouts;
using ProdKeeper.Core;

namespace ProdKeeper;

public sealed class ProjectOperationsPage : WorkspaceView
{
    private static readonly Operation[] Operations =
    [
        new("Run app", "run", "run", ["command", "shell", "cwd", "envSpec", "dbId"]),
        new("Build", "build", "build", ["command", "shell", "cwd", "envSpec", "dbId"]),
        new("Test", "test", "test", ["command", "shell", "cwd", "envSpec", "dbId"]),
        new("Backup", "backup", "backups", ["type", "source", "destDir", "exclude", "keep", "command", "shell", "cwd", "envSpec", "dbId"]),
        new("Deploy", "deploy", "deploys", ["deliveryMode", "publishId", "targetDir", "server", "port", "username", "passwordId", "remoteDir",
            "command", "shell", "cwd", "dbId", "branch",
            "strategy", "envId", "noHealth", "preTest", "backupId", "dbUpdateId", "ciGate",
            "parallel", "planCommand", "approval", "batches", "canarySteps", "canaryWait"]),
        new("Publish", "publish", "ops", ["deliveryMode", "shell", "command", "cwd", "projectFile", "buildFolder", "destDir", "keep", "zip", "versioned"]),
        new("SQL Server connection test", "database-test", "databaseTest", ["dbId"]),
        new("SQL Server restore", "database-restore", "databaseRestore", ["dbId", "restoreFile"]),
        new("Database update", "dbupdate", "ops", ["backupId", "command", "shell", "cwd", "envSpec", "dbId"])
    ];

    private static readonly Dictionary<string, string> Labels = new()
    {
        ["deliveryMode"] = "Method", ["projectFile"] = "Project file (optional)", ["buildFolder"] = "Build output folder",
        ["targetDir"] = "Destination folder", ["server"] = "Server", ["port"] = "Port", ["username"] = "Username",
        ["passwordId"] = "Password from Vault", ["remoteDir"] = "Remote folder",
        ["name"] = "Name", ["command"] = "Command", ["shell"] = "Shell",
        ["cwd"] = "Working directory (defaults to repository)", ["envSpec"] = "Environment variables",
        ["dbId"] = "Database from Vault", ["type"] = "Backup type (folder, command, or database)",
        ["dbVariable"] = "Database environment variable",
        ["source"] = "Source directory", ["destDir"] = "Destination directory", ["exclude"] = "Excluded patterns",
        ["restoreFile"] = "Backup file (.bak)", ["backupId"] = "Pre-update backup", ["keep"] = "Copies to keep (0 keeps all)", ["branch"] = "Required Git branch",
        ["strategy"] = "Deployment strategy", ["envId"] = "Environment",
        ["noHealth"] = "Skip post-deploy health check", ["preTest"] = "Run configured tests",
        ["publishId"] = "Deployment input", ["dbUpdateId"] = "Database update",
        ["parallel"] = "Run preparation steps in parallel", ["planCommand"] = "Dry-run command",
        ["ciGate"] = "GitHub Actions gate (off, warn, or block)", ["approval"] = "Approval (confirm or type)", ["batches"] = "Rolling batches",
        ["canarySteps"] = "Canary percentages", ["canaryWait"] = "Seconds between canary stages", ["zip"] = "ZIP archive", ["versioned"] = "Versioned output"
    };

    private static readonly HashSet<string> ToggleFields = ["zip", "versioned", "preTest", "parallel", "noHealth"];

    internal static event Action<string, string, string>? OperationCompleted;

    private readonly EncryptedProfile profile;
    private readonly string projectId;
    private readonly Operation[] availableOperations;
    private readonly Picker category = new() { Title = "Operation" };
    private readonly Picker items = new();
    private readonly VerticalStackLayout configCards = new() { Spacing = 12 };
    private readonly Layout form;
    private readonly Label output = new() { FontFamily = "Consolas" };
    private readonly VerticalStackLayout history = new() { Spacing = 0 };
    private readonly Label outcome = new() { FontFamily = "Consolas", IsVisible = false };
    private readonly Button save = new() { Text = "Save" };
    private readonly Button run = new() { Text = "Run" };
    private readonly Button add = new() { Text = "New configuration" };
    private readonly Button remove = new() { Text = "Delete configuration", Style = WorkspaceStyle.Get("DangerButton"), IsVisible = false };
    private readonly Button stop = new() { Text = "Cancel", IsEnabled = false };
    private readonly Dictionary<string, View> controls = [];
    private CancellationTokenSource? active;
    private bool restoring;
    private Action? refreshSelection;

    public ProjectOperationsPage(ContentPage host, EncryptedProfile profile, string projectId, string operationKind, string? group = null, bool consoleOnly = false, string? selectedConfig = null) : base(host)
    {
        this.profile = profile;
        this.projectId = projectId;
        form = operationKind == "publish" ? WorkspaceStyle.Stack()
            : new FlexLayout { Wrap = FlexWrap.Wrap, AlignItems = FlexAlignItems.Start, JustifyContent = FlexJustify.SpaceBetween };
        availableOperations = Operations.Where(operation => group switch
        {
            "database" => operation.Kind is "database-test" or "database-restore" or "dbupdate" or "backup",
            "project-settings" => operation.Kind is "run" or "build" or "test",
            _ => operation.Kind == operationKind
        }).ToArray();
        category.ItemsSource = availableOperations.Select(operation => operation.Label).ToArray();
        category.IsVisible = availableOperations.Length > 1;
        category.SelectedIndexChanged += (_, _) => RefreshItems();
        items.SelectedIndexChanged += (_, _) =>
        {
            remove.IsEnabled = items.SelectedItem is not null;
        };
        remove.Clicked += async (_, _) =>
        {
            if (items.SelectedItem is not Choice choice)
                return;
            await DeleteConfiguration(choice.Id);
        };
        save.Clicked += (_, _) => Save();
        stop.Clicked += (_, _) => active?.Cancel();

        run.Style = WorkspaceStyle.Get("PrimaryButton");
        var heading = group switch
        {
            "database" => "Database operations",
            "project-settings" => "Operations",
            _ => availableOperations[0].Label
        };
        if (consoleOnly)
        {
            stop.Text = "Stop";
            stop.Style = WorkspaceStyle.Get("DangerButton");
            Content = WorkspaceStyle.Stack(WorkspaceStyle.Output(output, scrollable: true), outcome, WorkspaceStyle.Actions(stop));
        }
        else
        {
            var editor = WorkspaceStyle.Stack(form, EditorFooter(save));
            void Configure(bool create)
            {
                if (active is not null) return;
                var previous = items.SelectedItem;
                if (create) items.SelectedIndex = -1;
                RefreshForm();
                var action = create ? "New" : "Edit";
                var title = Current.Kind is "publish" or "deploy" ? $"{action} {Current.Kind} configuration" : $"{action} configuration · {Current.Label}";
                Edit(title, editor, () => items.SelectedItem = previous);
            }
            add.Clicked += (_, _) => Configure(true);
            bool IsProjectCommand() => group == "project-settings" && category.SelectedIndex >= 0
                && Current.Kind is "run" or "build" or "test" && Host is MainPage;
            run.Clicked += async (_, _) =>
            {
                if (IsProjectCommand() && Host is MainPage main)
                    await main.StartProjectCommand(projectId, Current.Kind, Current.Label, () => Configure(false));
                else
                    await RunOperationAsync();
            };
            var edit = CommandButton("Configure", () => Configure(false));
            var separate = operationKind is "publish" or "deploy";

            var result = WorkspaceStyle.Stack(WorkspaceStyle.Output(output), outcome);
            var tabs = availableOperations.Select((operation, index) =>
            {
                var tab = CommandButton(operation.Label, () => category.SelectedIndex = index);
                tab.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled), source: category));
                return tab;
            }).ToArray();
            var title = new Label { Text = heading, IsVisible = group is not ("project-settings" or "database") && operationKind != "backup", FontAttributes = FontAttributes.Bold, MaxLines = 1, LineBreakMode = LineBreakMode.TailTruncation };
            var selector = WorkspaceStyle.Field(items, "Configuration");
            var emptyState = WorkspaceStyle.Caption(operationKind == "publish"
                ? "No publish configurations yet. Create one to build the project and write its output to a folder or ZIP."
                : "No deploy configurations yet. Create one to send a published output to a server or folder.", 13);
            void UpdateSelection()
            {
                if (category.SelectedIndex < 0) return;
                var picked = items.SelectedItem as Choice;
                var selected = picked is not null;
                var empty = IsCollection && items.ItemsSource.Count == 0;
                items.IsVisible = IsCollection && !empty && !separate;
                emptyState.IsVisible = separate && empty;
                edit.IsVisible = run.IsVisible = !IsCollection || selected;
                remove.IsVisible = IsCollection && selected;
                add.IsVisible = IsCollection;
                outcome.IsVisible = false;
                output.Text = "";
            }
            void RenderCards()
            {
                configCards.Children.Clear();
                UpdateSelection();
                if (items.ItemsSource is not IEnumerable<Choice> choices)
                    return;
                var project = Project(profile.ReadProjects());
                var kind = Current.Kind;
                foreach (var choice in choices)
                {
                    var config = Collection(project).FirstOrDefault(item => ProjectOperations.Text(item, "id") == choice.Id);
                    var info = new VerticalStackLayout { Spacing = 4 };
                    info.Children.Add(new Label
                    {
                        Text = choice.Name, FontAttributes = FontAttributes.Bold, FontSize = 15,
                        LineBreakMode = LineBreakMode.WordWrap
                    });
                    if (config is not null)
                    {
                        var summary = WorkspaceStyle.Caption(DescribeOperation(kind, config), 13);
                        summary.LineBreakMode = LineBreakMode.WordWrap;
                        info.Children.Add(summary);
                    }
                    var cardRun = new Button { Text = Current.Label, Style = WorkspaceStyle.Get("PrimaryButton") };
                    cardRun.Clicked += async (_, _) =>
                    {
                        if (active is not null) return;
                        items.SelectedItem = choice;
                        await RunOperationAsync();
                    };
                    cardRun.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled), source: run));
                    var cardEdit = CommandButton("Edit", () =>
                    {
                        items.SelectedItem = choice;
                        Configure(false);
                    });
                    cardEdit.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled), source: save));
                    var cardRemove = new Button { Text = "Delete", Style = WorkspaceStyle.Get("DangerButton") };
                    cardRemove.Clicked += async (_, _) => await DeleteConfiguration(choice.Id);
                    cardRemove.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled), source: run));
                    var cardButtons = new List<View> { cardRun, cardEdit };
                    if (kind == "publish")
                    {
                        var destinationPath = config is null ? "" : ProjectOperations.Text(config, "destDir");
                        var cardOpen = new Button { Text = "Open" };
                        cardOpen.Clicked += async (_, _) =>
                        {
                            try
                            {
                                if (destinationPath.Length == 0)
                                {
                                    ((MainPage)Host).ShowToast("No destination folder configured.", "warn");
                                    return;
                                }
                                if (!Directory.Exists(destinationPath))
                                {
                                    ((MainPage)Host).ShowToast("Destination folder not found.", "warn");
                                    return;
                                }
                                await global::Windows.System.Launcher.LaunchFolderPathAsync(Path.GetFullPath(destinationPath));
                            }
                            catch (Exception error) { ((MainPage)Host).ShowToast(error.Message, "fail"); }
                        };
                        cardOpen.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled), source: run));
                        cardButtons.Add(cardOpen);
                    }
                    cardButtons.Add(cardRemove);
                    var actions = new HorizontalStackLayout
                    {
                        Spacing = 8,
                        VerticalOptions = LayoutOptions.Center
                    };
                    foreach (var button in cardButtons)
                        actions.Children.Add(button);
                    var header = new Grid
                    {
                        ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)],
                        RowDefinitions = [new(GridLength.Auto), new(GridLength.Auto)],
                        ColumnSpacing = 12
                    };
                    header.Add(info);
                    header.Add(actions, 1);
                    void ArrangeHeader()
                    {
                        var wide = header.Width >= 480;
                        Grid.SetRow(actions, wide ? 0 : 1);
                        Grid.SetColumn(actions, wide ? 1 : 0);
                        Grid.SetColumnSpan(actions, wide ? 1 : 2);
                        Grid.SetColumnSpan(info, wide ? 1 : 2);
                        // An unused second row still adds RowSpacing, which pushes the card content off center.
                        header.RowSpacing = wide ? 0 : 10;
                        actions.HorizontalOptions = wide ? LayoutOptions.End : LayoutOptions.Start;
                    }
                    header.SizeChanged += (_, _) => ArrangeHeader();
                    ArrangeHeader();
                    configCards.Children.Add(WorkspaceStyle.Section("", header));
                }
            }
            edit.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled), source: save));
            refreshSelection = separate ? RenderCards : UpdateSelection;
            items.SelectedIndexChanged += (_, _) => UpdateSelection();
            category.SelectedIndexChanged += (_, _) =>
            {
                WorkspaceStyle.SelectTab(tabs, tabs[category.SelectedIndex]);
                run.Text = Current.Kind switch
                {
                    "database-test" => "Test connection",
                    "database-restore" => "Restore database",
                    "dbupdate" => "Run update",
                    "backup" => "Run backup",
                    _ => Current.Label
                };
                result.IsVisible = !IsProjectCommand();
            };
            stop.IsVisible = false;
            var recent = WorkspaceStyle.Section("Recent operations", history);
            recent.SetBinding(IsVisibleProperty, new Binding(nameof(IsVisible), source: history));
            if (separate)
            {
                add.Text = "+ New configuration";
                add.Style = WorkspaceStyle.Get("PrimaryButton");
                HeaderAction = add;
                Content = WorkspaceStyle.Stack(configCards, emptyState, result, recent);
            }
            else
            {
                var navigation = WorkspaceStyle.Tabs(tabs);
                var divider = WorkspaceStyle.Divider();
                divider.IsVisible = navigation.IsVisible;
                Content = WorkspaceStyle.Stack(
                    title,
                    WorkspaceStyle.Section("", navigation, divider, selector,
                        WorkspaceStyle.Actions(run, stop, edit, add, remove)), result, recent);
            }
        }
        category.SelectedIndex = Array.FindIndex(availableOperations, operation => operation.Kind == operationKind);
        if (!consoleOnly) RefreshHistory();
        if (selectedConfig is not null && IsCollection && items.ItemsSource is IEnumerable<Choice> choices &&
            choices.Any(choice => choice.Id == selectedConfig))
            RefreshItems(selectedConfig);
    }

    internal override void Deactivate()
    {
        if (!restoring)
            active?.Cancel();
    }

    private Operation Current => availableOperations[category.SelectedIndex];

    private JsonObject Project(JsonObject data) =>
        data["projects"]!.AsArray().OfType<JsonObject>().First(project => ProjectOperations.Text(project, "id") == projectId);

    private bool IsCollection => Current.Group is "backups" or "ops" or "deploys";

    private IEnumerable<JsonObject> Collection(JsonObject project) =>
        (project[Current.Group] as JsonArray ?? []).OfType<JsonObject>()
            .Where(item => Current.Group != "ops" ||
                ProjectOperations.Text(item, "type") == (Current.Kind == "dbupdate" ? "db" : "publish") &&
                ProjectOperations.Text(item, "deployId").Length == 0);

    private JsonObject? Selection(JsonObject project) => IsCollection
        ? Collection(project).FirstOrDefault(item => ProjectOperations.Text(item, "id") == (items.SelectedItem as Choice)?.Id)
        : project[Current.Group] as JsonObject;

    private void RefreshItems(string? select = null)
    {
        add.IsVisible = IsCollection;
        var choices = IsCollection ? Collection(Project(profile.ReadProjects()))
            .Select(item => new Choice(ProjectOperations.Text(item, "id"), ProjectOperations.Text(item, "name", ProjectOperations.Text(item, "url"))))
            .ToList() : [];
        items.ItemsSource = choices;
        items.SelectedItem = choices.Find(choice => choice.Id == select) ?? choices.FirstOrDefault();
        remove.IsVisible = IsCollection && items.SelectedItem is not null;
        remove.IsEnabled = items.SelectedItem is not null;
        refreshSelection?.Invoke();
    }

    private async Task DeleteConfiguration(string id)
    {
        if (active is not null)
            return;
        var name = (items.ItemsSource as IEnumerable<Choice>)?.FirstOrDefault(choice => choice.Id == id)?.Name ?? "";
        if (!await ShowAlertAsync("Delete configuration", $"Delete \"{name}\"? The history is kept.", "Delete", "Cancel"))
            return;
        try
        {
            var data = profile.ReadProjects();
            var project = Project(data);
            var collection = project[Current.Group] as JsonArray;
            var target = collection?.OfType<JsonObject>().FirstOrDefault(item => ProjectOperations.Text(item, "id") == id);
            if (target is null)
                return;
            collection!.Remove(target);
            foreach (var deploy in (project["deploys"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (ProjectOperations.Text(deploy, "backupId") == id)
                    deploy["backupId"] = "";
                if (ProjectOperations.Text(deploy, "dbUpdateId") == id)
                    deploy["dbUpdateId"] = "";
                if (ProjectOperations.Text(deploy, "publishId") == id)
                    deploy["publishId"] = "";
            }
            profile.SaveProjects(data);
            RefreshItems();
            ((MainPage)Host).ShowToast("Configuration deleted", "ok");
            outcome.IsVisible = false;
            output.Text = "";
            (Host as MainPage)?.SyncAlerts();
        }
        catch (Exception error) { WorkspaceStyle.SetOutput(output, error.Message, failed: true); }
    }

    private void RefreshForm()
    {
        var data = profile.ReadProjects();
        var project = Project(data);
        var settings = Selection(project) ?? new JsonObject();
        form.Children.Clear();
        controls.Clear();
        var groups = new Dictionary<string, View>();
        foreach (var field in IsCollection ? new[] { "name" }.Concat(Current.Fields) : Current.Fields)
        {
            var value = ProjectOperations.Text(settings, field);
            View input = field switch
            {
                "deliveryMode" => MethodPicker(settings),
                "passwordId" => ReferencePicker(project, field, value),
                "remoteDir" => new Entry { Text = value, Placeholder = "/releases" },
                "buildFolder" => new Entry { Text = value, Placeholder = "e.g. dist or build" },
                "envSpec" => new Editor { Text = value, Placeholder = "NAME=value or NAME=@VaultLabel, one per line", AutoSize = EditorAutoSizeOption.TextChanges, MinimumHeightRequest = 65 },
                _ when ToggleFields.Contains(field) => new Switch { IsToggled = settings[field]?.GetValue<bool>() == true },
                "strategy" => StrategyPicker(value),
                "shell" => new Picker
                {
                    ItemsSource = new List<Choice> { new("cmd", "Command Prompt"), new("powershell", "PowerShell") },
                    SelectedIndex = value == "powershell" ? 1 : 0
                },
                "publishId" => DeploymentInput(data, project, settings),
                "dbId" or "envId" or "backupId" or "dbUpdateId" => ReferencePicker(project, field, value),
                "command" or "planCommand" => new Editor { Text = value, AutoSize = EditorAutoSizeOption.TextChanges, MinimumHeightRequest = 65 },
                _ => new Entry { Text = value }
            };
            var label = field == "cwd" && Current.Kind == "publish" ? "Source folder" : Labels[field];
            var group = WorkspaceStyle.Field(
                field is "source" or "destDir" or "cwd" or "targetDir" or "projectFile" or "buildFolder"
                    ? FolderInput((Entry)input, field == "projectFile") : input, label);
            groups.Add(field, group);
            controls.Add(field, input);
            if (Current.Kind == "publish")
                continue;
            group.Margin = new Thickness(0, 0, 0, 12);
            group.MinimumWidthRequest = 205;
            FlexLayout.SetBasis(group, new FlexBasis(input is Editor || field is "publishId" or "targetDir" or "remoteDir" ? 1f : .49f, true));
            form.Children.Add(group);
            if (field == "dbId" && Current.Fields.Contains("command"))
                AddDatabaseVariable(settings, (Picker)input);
        }
        if (Current.Kind == "publish")
        {
            form.Children.Add(WorkspaceStyle.AdaptiveGrid([groups["name"], groups["deliveryMode"]], 205));
            var hint = WorkspaceStyle.Caption("Write the command output to \"{output}\".", 13);
            hint.SetBinding(IsVisibleProperty, new Binding(nameof(IsVisible), source: controls["command"]));
            form.Children.Add(WorkspaceStyle.Section("Source", groups["cwd"], groups["projectFile"],
                groups["buildFolder"], groups["shell"], groups["command"], hint));
            var versions = (Switch)controls["versioned"];
            groups["keep"].IsVisible = versions.IsToggled;
            versions.Toggled += (_, e) => groups["keep"].IsVisible = e.Value;
            form.Children.Add(WorkspaceStyle.Section("Output", groups["destDir"],
                WorkspaceStyle.AdaptiveGrid([groups["zip"], groups["versioned"]], 150), groups["keep"]));
        }
        if (controls.GetValueOrDefault("deliveryMode") is Picker method)
        {
            void UpdateMethod()
            {
                var id = (method.SelectedItem as Choice)?.Id;
                var custom = id == "custom";
                controls["shell"].IsVisible = controls["command"].IsVisible = custom;
                if (Current.Kind == "publish")
                {
                    ((Entry)controls["cwd"]).Placeholder = id == "folder" ? null : ProjectOperations.Text(project, "repoPath");
                    groups["projectFile"].IsVisible = id == "dotnet";
                    groups["buildFolder"].IsVisible = id == "npm";
                    return;
                }
                groups["targetDir"].IsVisible = id is "local" or "network";
                groups["server"].IsVisible = groups["port"].IsVisible = groups["username"].IsVisible =
                    groups["remoteDir"].IsVisible = id is "ftp" or "ftps" or "sftp";
                groups["passwordId"].IsVisible = id is "ftp" or "ftps";
                ((Entry)controls["port"]).Placeholder = id == "sftp" ? "22" : "21";
                groups["cwd"].IsVisible = groups["dbId"].IsVisible = groups["strategy"].IsVisible = groups["planCommand"].IsVisible = custom;
                var strategy = ((Picker)controls["strategy"]).SelectedItem as Choice;
                groups["batches"].IsVisible = custom && strategy?.Id == "rolling";
                groups["canarySteps"].IsVisible = groups["canaryWait"].IsVisible = custom && strategy?.Id == "canary";
            }
            method.SelectedIndexChanged += (_, _) => UpdateMethod();
            if (controls.GetValueOrDefault("strategy") is Picker strategy)
                strategy.SelectedIndexChanged += (_, _) => UpdateMethod();
            UpdateMethod();
        }
    }

    private static string DescribeOperation(string kind, JsonObject settings)
    {
        var mode = ProjectOperations.Text(settings, "deliveryMode");
        if (mode.Length == 0 && ProjectOperations.Text(settings, "command").Length > 0)
            mode = "custom";
        if (kind == "publish")
        {
            var method = mode switch
            {
                "dotnet" => ".NET · Release", "npm" => "npm · Build", "folder" => "Copy folder",
                "custom" => "Custom command", _ => "No method"
            };
            var format = settings["zip"]?.GetValue<bool>() == true ? "ZIP archive" : "Folder";
            var version = settings["versioned"]?.GetValue<bool>() == true ? "Versioned" : "Unversioned";
            return $"{method}  ·  {format}  ·  {version}";
        }
        var deployment = mode switch
        {
            "local" => "Local folder", "network" => "Network share", "ftps" => "FTP with TLS",
            "ftp" => "FTP (unencrypted)", "sftp" => "SFTP · SSH key", "custom" => "Custom command",
            _ => "No method"
        };
        var target = mode switch
        {
            "local" or "network" => ProjectOperations.Text(settings, "targetDir"),
            "ftp" or "ftps" or "sftp" => ProjectOperations.Text(settings, "server") + ProjectOperations.Text(settings, "remoteDir"),
            _ => ""
        };
        return target.Length > 0 ? $"{deployment} · Destination: {target}" : deployment;
    }

    private Picker MethodPicker(JsonObject settings)
    {
        List<Choice> choices = Current.Kind == "publish"
            ? [new("dotnet", ".NET · Release"), new("npm", "npm · Build"), new("folder", "Copy folder")]
            : [new("local", "Local folder"), new("network", "Network share"), new("ftps", "FTP with TLS"),
               new("ftp", "FTP (unencrypted)"), new("sftp", "SFTP · SSH key")];
        choices.Add(new("custom", "Custom command"));
        var selected = ProjectOperations.Text(settings, "deliveryMode");
        if (selected.Length == 0 && ProjectOperations.Text(settings, "command").Length > 0)
            selected = "custom";
        return new Picker { ItemsSource = choices, SelectedIndex = choices.FindIndex(choice => choice.Id == selected) };
    }

    private static Picker StrategyPicker(string value)
    {
        var choices = new List<Choice> { new("direct", "Direct"), new("rolling", "Rolling"), new("canary", "Canary") };
        var selected = choices.FindIndex(choice => choice.Id == value);
        if (selected < 0 && value.Length > 0)
        {
            selected = choices.Count;
            choices.Add(new Choice(value, value));
        }
        return new Picker { ItemsSource = choices, SelectedIndex = Math.Max(0, selected) };
    }

    private View FolderInput(Entry path, bool projectFile = false)
    {
        var row = new Grid
        {
            ColumnDefinitions = new ColumnDefinitionCollection(
                new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)),
            ColumnSpacing = 8
        };
        var browse = new Button { Text = "Browse…", Style = WorkspaceStyle.Get("NavButton") };
        browse.Clicked += async (_, _) =>
        {
            try
            {
                if (projectFile)
                {
                    var file = await FilePicker.Default.PickAsync(new PickOptions
                    {
                        PickerTitle = "Select .NET project",
                        FileTypes = new FilePickerFileType(new Dictionary<DevicePlatform, IEnumerable<string>>
                        {
                            [DevicePlatform.WinUI] = [".csproj", ".fsproj", ".vbproj"]
                        })
                    });
                    if (file != null)
                    {
                        path.Text = file.FullPath;
                        ((Entry)controls["cwd"]).Text = Path.GetDirectoryName(file.FullPath);
                    }
                    return;
                }
                if (Host.Window?.Handler?.PlatformView is not Microsoft.UI.Xaml.Window window)
                    return;
                var picker = new Windows.Storage.Pickers.FolderPicker();
                picker.FileTypeFilter.Add("*");
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
                if (await picker.PickSingleFolderAsync() is { } folder)
                    path.Text = folder.Path;
            }
            catch (Exception error) { WorkspaceStyle.FieldError(path, error.Message); }
        };
        row.Add(path);
        row.Add(browse, 1);
        return row;
    }

    private void AddDatabaseVariable(JsonObject settings, Picker database)
    {
        var type = controls.GetValueOrDefault("type") as Entry;
        var original = ProjectOperations.Text(settings, "dbId");
        var variable = new Entry
        {
            Text = ProjectOperations.Text(settings, "dbVariable"),
            Placeholder = "e.g. DATABASE_URL",
            IsSpellCheckEnabled = false, IsTextPredictionEnabled = false
        };
        if (original.Length > 0 && variable.Text.Length == 0)
        {
            var entry = (profile.ReadVault()["entries"] as JsonArray)?.OfType<JsonObject>()
                .FirstOrDefault(item => ProjectOperations.Text(item, "id") == original);
            if (entry != null)
                variable.Text = ProjectOperations.LegacyDatabaseVariable(settings, entry);
        }
        var group = WorkspaceStyle.Field(variable, Labels["dbVariable"]);
        group.Margin = new Thickness(0, 0, 0, 12);
        group.MinimumWidthRequest = 205;
        FlexLayout.SetBasis(group, new FlexBasis(.49f, true));
        form.Children.Add(group);
        controls.Add("dbVariable", variable);
        var method = controls.GetValueOrDefault("deliveryMode") as Picker;
        void Update() => variable.IsVisible = (method == null || method.SelectedItem is Choice { Id: "custom" })
            && database.SelectedItem is Choice { Id.Length: > 0 }
            && (type == null || type.Text?.Trim() == "command");
        var previous = original;
        database.SelectedIndexChanged += (_, _) =>
        {
            var selected = (database.SelectedItem as Choice)?.Id ?? "";
            if (selected != previous)
                variable.Text = "";
            previous = selected;
            Update();
        };
        if (type != null)
            type.TextChanged += (_, _) => Update();
        if (method != null)
            method.SelectedIndexChanged += (_, _) => Update();
        Update();
    }

    private Picker DeploymentInput(JsonObject data, JsonObject project, JsonObject settings)
    {
        var path = ProjectOperations.Text(settings, "artifactPath");
        var selected = path.Length > 0 ? "file:" + path : ProjectOperations.Text(settings, "publishId");
        var choices = new List<Choice> { new("", "None") };
        var paths = (data["history"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(row => ProjectOperations.Text(row, "projectId") == projectId &&
                ProjectOperations.Text(row, "kind") == "publish" && ProjectOperations.Text(row, "status") == "ok")
            .Select(row => ProjectOperations.Text(row, "file")).Append(path)
            .Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var outputPath in paths)
            choices.Add(new("file:" + outputPath, $"Use existing · {outputPath}"));
        foreach (var spec in (project["ops"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(item => ProjectOperations.Text(item, "type") == "publish" && ProjectOperations.Text(item, "id").Length > 0))
            choices.Add(new(ProjectOperations.Text(spec, "id"), "Publish first · " + ProjectOperations.Text(spec, "name")));
        var current = choices.Find(c => c.Id == selected);
        if (current == null)
        {
            current = new Choice(selected, "Unavailable configuration");
            choices.Add(current);
        }
        return new Picker { ItemsSource = choices, SelectedItem = current };
    }

    private Picker ReferencePicker(JsonObject project, string field, string selected)
    {
        var document = field is "dbId" or "passwordId" ? profile.ReadVault() : project;
        var group = field switch
        {
            "dbId" or "passwordId" => "entries", "envId" => "envs", "backupId" => "backups", _ => "ops"
        };
        var choices = new List<Choice> { new("", "None") };
        foreach (var item in (document[group] as JsonArray ?? []).OfType<JsonObject>())
        {
            var id = ProjectOperations.Text(item, "id");
            if (id.Length == 0)
                continue;
            var type = ProjectOperations.Text(item, "type");
            var owner = ProjectOperations.Text(item, "projectId");
            if (field == "passwordId" && (owner.Length != 0 && owner != projectId ||
                ProjectOperations.Text(item, "kind") == "db" || ProjectOperations.Text(item, "secret").Length == 0))
                continue;
            if (field == "dbId" && (ProjectOperations.Text(item, "kind") != "db" || (owner.Length != 0 && owner != projectId)) ||
                field == "dbUpdateId" && type != "db")
                continue;
            choices.Add(new Choice(id, ProjectOperations.Text(item, field is "dbId" or "passwordId" ? "label" : "name", id)));
        }
        var current = choices.Find(choice => choice.Id == selected);
        if (current is null)
        {
            current = new Choice(selected, "Unavailable configuration");
            choices.Add(current);
        }
        return new Picker { ItemsSource = choices, SelectedItem = current };
    }

    private void Save()
    {
        FormError.Text = "";
        View? validating = null;
        try
        {
            var data = profile.ReadProjects();
            var project = Project(data);
            var settings = Selection(project);
            if (settings is null)
            {
                settings = new JsonObject();
                if (IsCollection)
                {
                    settings["id"] = Guid.NewGuid().ToString();
                    if (Current.Group == "ops")
                        settings["type"] = Current.Kind == "dbupdate" ? "db" : "publish";
                    var collection = (JsonArray)(project[Current.Group] ??= new JsonArray());
                    collection.Add(settings);
                }
                else
                    project[Current.Group] = settings;
            }

            foreach (var (field, input) in controls)
            {
                if (input is Switch toggle)
                {
                    settings[field] = toggle.IsToggled;
                    continue;
                }

                var text = input switch
                {
                    Editor editor => editor.Text,
                    Picker picker => (picker.SelectedItem as Choice)?.Id,
                    _ => ((Entry)input).Text
                };
                if (field == "publishId")
                {
                    var existing = text?.StartsWith("file:", StringComparison.Ordinal) == true;
                    settings["artifactPath"] = existing ? text![5..] : "";
                    settings[field] = existing ? "" : text ?? "";
                }
                else if (field == "keep")
                {
                    if (Current.Kind == "publish" && !((Switch)controls["versioned"]).IsToggled)
                        continue;
                    if (!string.IsNullOrWhiteSpace(text) && (!int.TryParse(text, out var keep) || keep < 0))
                    {
                        WorkspaceStyle.FieldError(input, "Copies to keep must be a nonnegative number.");
                        return;
                    }
                    settings[field] = int.TryParse(text, out var number) ? number : 0;
                }
                else
                    settings[field] = text?.Trim() ?? "";
            }

            var mode = ProjectOperations.Text(settings, "deliveryMode");
            if (controls.ContainsKey("deliveryMode"))
            {
                void Require(string field, string message)
                {
                    if (ProjectOperations.Text(settings, field).Length > 0) return;
                    validating = controls[field];
                    throw new InvalidOperationException(message);
                }
                Require("deliveryMode", "Select a method.");
                if (mode == "custom") Require("command", "Enter a command.");
                if (Current.Kind == "publish")
                {
                    if (mode == "folder" || mode != "custom" && ProjectOperations.Text(project, "repoPath").Length == 0)
                        Require("cwd", "Choose a source folder.");
                    if (mode == "npm") Require("buildFolder", "Specify the folder created by npm run build.");
                    Require("destDir", "Choose a destination folder.");
                }
                else if (mode != "custom")
                {
                    if (ProjectOperations.Text(settings, "artifactPath").Length == 0)
                        Require("publishId", "Select a publish configuration or output.");
                    if (mode is "local" or "network")
                        Require("targetDir", "Choose a destination folder.");
                    else
                    {
                        Require("server", "Enter the server hostname.");
                        Require("username", "Enter the server username.");
                        Require("remoteDir", "Enter the remote folder.");
                        if (mode != "sftp") Require("passwordId", "Choose a password.");
                    }
                }
            }
            if (controls.ContainsKey("dbVariable") && (Current.Kind != "deploy" || mode == "custom"))
            {
                var id = ProjectOperations.Text(settings, "dbId");
                if (id.Length == 0 || Current.Kind == "backup" && ProjectOperations.Text(settings, "type") != "command")
                    settings["dbVariable"] = "";
                else
                {
                    var vault = profile.ReadVault();
                    validating = controls["dbId"];
                    ProjectOperations.DatabaseEntry(settings, vault, projectId);
                    validating = controls["dbVariable"];
                    ProjectOperations.ValidateDatabaseVariable(ProjectOperations.Text(settings, "dbVariable"));
                    validating = null;
                }
            }
            if (IsCollection && ProjectOperations.Text(settings, "name").Length == 0)
            {
                WorkspaceStyle.FieldError(controls["name"], "Enter a configuration name.");
                return;
            }
            profile.SaveProjects(data);
            RefreshItems(ProjectOperations.Text(settings, "id"));
            FinishEdit();
            ((MainPage)Host).ShowToast("Configuration saved", "ok");
            outcome.IsVisible = false;
            output.Text = "";
        }
        catch (Exception error)
        {
            if (validating is null) ShowError(error);
            else WorkspaceStyle.FieldError(validating, error.Message);
        }
    }

    internal async Task RunOperationAsync()
    {
        if (active is not null)
            return;
        outcome.IsVisible = false;
        var project = Project(profile.ReadProjects());
        var settings = Selection(project);
        if (settings is null)
        {
            if (items.IsVisible)
                WorkspaceStyle.FieldError(items, "Save and select a configuration first.");
            else
                WorkspaceStyle.SetOutput(output, "Save a configuration first.", failed: true);
            return;
        }

        var operation = Current;
        if (operation.Kind == "dbupdate" &&
            !await ShowAlertAsync("Run database update", "Apply the saved database update command?", "Run update", "Cancel"))
            return;
        if (operation.Kind == "database-restore")
        {
            try
            {
                var target = ProjectOperations.DatabaseTarget(settings, profile.ReadVault(), projectId);
                var answer = await PromptAsync("Restore database",
                    $"This replaces data on {target}. Type the full target name to authorize restoration.",
                    validate: text => text.Trim() == target ? null : "The target name does not match.");
                if (!string.Equals(answer?.Trim(), target, StringComparison.Ordinal))
                    return;
            }
            catch (Exception error)
            {
                WorkspaceStyle.SetOutput(output, error.Message, failed: true);
                return;
            }
        }
        if (active is not null)
            return;
        using var request = new CancellationTokenSource();
        active = request;
        restoring = operation.Kind == "database-restore";
        category.IsEnabled = items.IsEnabled = form.IsEnabled = save.IsEnabled = add.IsEnabled = run.IsEnabled = false;
        remove.IsEnabled = false;
        stop.IsVisible = stop.IsEnabled = operation.Kind != "database-restore";
        WorkspaceStyle.SetOutput(output, "Running…");
        string? exitCode = null;
        var buffer = new StringBuilder();
        var outputChanged = false;
        var consoleRefresh = Host.Dispatcher.CreateTimer();
        consoleRefresh.Interval = TimeSpan.FromMilliseconds(120);
        void FlushOutput(object? sender, EventArgs args)
        {
            string snapshot;
            lock (buffer)
            {
                if (!outputChanged) return;
                snapshot = buffer.ToString();
                outputChanged = false;
            }
            output.Text = snapshot;
        }
        consoleRefresh.Tick += FlushOutput;
        var started = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var status = "fail";
        string? artifact = null;
        try
        {
            var vault = profile.ReadVault();
            consoleRefresh.Start();
            void Append(string line)
            {
                lock (buffer)
                {
                    buffer.AppendLine(line);
                    outputChanged = true;
                    if (buffer.Length > 12000)
                        buffer.Remove(0, buffer.Length - 12000);
                }
            }
            var result = operation.Kind == "deploy"
                ? await Task.Run(() => ProjectOperations.DeployAsync(project, settings, vault, Append, ApproveAsync, request.Token))
                : await Task.Run(() => ProjectOperations.RunAsync(operation.Kind, project, settings, vault, Append, request.Token));
            artifact = result.Artifact;
            status = result.ExitCode == 0 ? "ok" : "fail";
            exitCode = $"Exit code {result.ExitCode}";
            output.Text = $"{buffer}\n{artifact}".Trim();
        }
        catch (OperationCanceledException error) when (request.IsCancellationRequested || operation.Kind == "deploy" && error.CancellationToken == default)
        {
            status = "cancel";
            output.Text = "Operation canceled.";
        }
        catch (Exception error) { WorkspaceStyle.SetOutput(output, error.Message, failed: true); }
        finally
        {
            consoleRefresh.Stop();
            consoleRefresh.Tick -= FlushOutput;
            outcome.Text = exitCode ?? WorkspaceStyle.ResultText(status);
            WorkspaceStyle.ApplyStatusColor(outcome, Label.TextColorProperty, status);
            outcome.IsVisible = true;
            active = null;
            restoring = false;
            category.IsEnabled = items.IsEnabled = form.IsEnabled = save.IsEnabled = add.IsEnabled = run.IsEnabled = true;
            remove.IsEnabled = items.SelectedItem is not null;
            stop.IsEnabled = false;
            stop.IsVisible = false;
            if (profile.IsUnlocked)
            {
                var log = exitCode is null ? output.Text : $"{output.Text}\n{exitCode}".Trim();
                try { Record(operation, settings, started, status, artifact, log); }
                catch (Exception error)
                {
                    outcome.Text += "\nCould not save history. " + error.Message;
                    WorkspaceStyle.ApplyStatusColor(outcome, Label.TextColorProperty, "fail");
                }
                OperationCompleted?.Invoke(projectId, ProjectOperations.Text(settings, "name", operation.Label), status);
            }
        }
    }

    private Task<bool> ApproveAsync(string target, string message, bool requireName) =>
        Microsoft.Maui.ApplicationModel.MainThread.InvokeOnMainThreadAsync(async () =>
        {
            if (active?.IsCancellationRequested != false || !IsLoaded)
                return false;
            if (!requireName)
                return await ShowAlertAsync("Approve deployment", message, "Deploy", "Cancel");
            var answer = await PromptAsync("Approve deployment", message + "\nType the target name to authorize deployment.",
                validate: text => text.Trim() == target ? null : "The target name does not match.");
            return string.Equals(answer?.Trim(), target, StringComparison.Ordinal);
        });

    private void Record(Operation operation, JsonObject settings, long started, string status, string? artifact, string logText)
    {
        var data = profile.ReadProjects();
        var entries = (JsonArray)(data["history"] ??= new JsonArray());
        var log = (JsonArray)(data["runlog"] ??= new JsonArray());
        var ended = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var title = ProjectOperations.Text(settings, "name", operation.Label);
        var id = Guid.NewGuid().ToString();
        entries.Insert(0, new JsonObject
        {
            ["id"] = id, ["projectId"] = projectId, ["refId"] = ProjectOperations.Text(settings, "id"),
            ["kind"] = operation.Kind, ["title"] = title, ["status"] = status,
            ["start"] = started, ["end"] = ended, ["file"] = artifact, ["log"] = logText
        });
        log.Add(new JsonObject
        {
            ["id"] = id, ["pid"] = projectId, ["k"] = operation.Kind, ["n"] = title,
            ["s"] = status, ["t"] = started, ["d"] = ended - started, ["a"] = 0
        });
        while (entries.Count > 400)
            entries.RemoveAt(entries.Count - 1);
        while (log.Count > 20000)
            log.RemoveAt(0);
        profile.SaveProjects(data);
        if (history.Parent is not null) RefreshHistory();
    }

    internal void RefreshHistory()
    {
        var data = profile.ReadProjects();
        var entries = (data["history"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(item => ProjectOperations.Text(item, "projectId") == projectId)
            .Where(item => ProjectOperations.Text(item, "kind") != "health")
            .Where(item => Current.Kind is not ("publish" or "deploy") || ProjectOperations.Text(item, "kind") == Current.Kind)
            .Take(15);
        history.Children.Clear();
        var rows = entries.ToArray();
        history.IsVisible = rows.Length > 0;
        foreach (var item in rows)
            ((MainPage)Host).AddOperationRow(history, item);
    }

    private sealed record Operation(string Label, string Kind, string Group, string[] Fields);
    private sealed record Choice(string Id, string Name)
    {
        public override string ToString() => Name;
    }
}
