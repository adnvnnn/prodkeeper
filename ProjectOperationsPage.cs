using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Maui.Layouts;
using ProdKeeper.Core;

namespace ProdKeeper;

public sealed class ProjectOperationsPage : WorkspaceView
{
    private static readonly Operation[] Operations =
    [
        new("Health check", "health", "envs", ["url", "checkUrl", "method", "headers", "expect", "keyword"]),
        new("Run app", "run", "run", ["command", "shell", "cwd", "envSpec", "dbId"]),
        new("Build", "build", "build", ["command", "shell", "cwd", "envSpec", "dbId"]),
        new("Test", "test", "test", ["command", "shell", "cwd", "envSpec", "dbId"]),
        new("Backup", "backup", "backups", ["type", "source", "destDir", "exclude", "keep", "command", "shell", "cwd", "envSpec", "dbId"]),
        new("Deploy", "deploy", "deploys", ["command", "shell", "cwd", "envSpec", "dbId", "branch",
            "strategy", "envId", "noHealth", "preTest", "backupId", "publishId", "dbUpdateId", "ciGate",
            "parallel", "planCommand", "approval", "batches", "canarySteps", "canaryWait"]),
        new("Publish", "publish", "ops", ["shell", "command", "cwd", "destDir", "keep", "zip", "versioned"]),
        new("SQL Server connection test", "database-test", "databaseTest", ["dbId"]),
        new("SQL Server restore", "database-restore", "databaseRestore", ["dbId", "restoreFile"]),
        new("Database update", "dbupdate", "ops", ["backupId", "command", "shell", "cwd", "envSpec", "dbId"])
    ];

    private static readonly Dictionary<string, string> Labels = new()
    {
        ["name"] = "Name", ["url"] = "Site URL", ["checkUrl"] = "Health-check URL",
        ["method"] = "HTTP method", ["headers"] = "Request headers", ["expect"] = "Expected HTTP status",
        ["keyword"] = "Required response text", ["command"] = "Command", ["shell"] = "Shell",
        ["cwd"] = "Working directory (defaults to repository)", ["envSpec"] = "Environment variables",
        ["dbId"] = "Database from Vault", ["type"] = "Backup type (folder, command, or database)",
        ["dbVariable"] = "Database environment variable",
        ["source"] = "Source directory", ["destDir"] = "Destination directory", ["exclude"] = "Excluded patterns",
        ["restoreFile"] = "Backup file (.bak)", ["backupId"] = "Pre-update backup", ["keep"] = "Copies to keep (0 keeps all)", ["branch"] = "Required Git branch",
        ["strategy"] = "Deployment strategy", ["envId"] = "Environment",
        ["noHealth"] = "Skip post-deploy health check", ["preTest"] = "Run configured tests",
        ["publishId"] = "Deployment input (optional)", ["dbUpdateId"] = "Database update",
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
    private readonly Picker items = new() { Title = "Saved configuration" };
    private readonly Layout form;
    private readonly Label output = new() { FontFamily = "Consolas" };
    private readonly VerticalStackLayout history = new() { Spacing = 8 };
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
            "project-settings" => operation.Kind is "run" or "build" or "test" or "health",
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
            if (!await ShowAlertAsync("Delete configuration", $"Delete \"{choice.Name}\"? The history is kept.", "Delete", "Cancel"))
                return;
            try
            {
                var data = profile.ReadProjects();
                var project = Project(data);
                var collection = project[Current.Group] as JsonArray;
                var target = collection?.OfType<JsonObject>().FirstOrDefault(item => ProjectOperations.Text(item, "id") == choice.Id);
                if (target is null)
                    return;
                collection!.Remove(target);
                foreach (var deploy in (project["deploys"] as JsonArray ?? []).OfType<JsonObject>())
                {
                    if (ProjectOperations.Text(deploy, "backupId") == choice.Id)
                        deploy["backupId"] = "";
                    if (ProjectOperations.Text(deploy, "dbUpdateId") == choice.Id)
                        deploy["dbUpdateId"] = "";
                    if (ProjectOperations.Text(deploy, "publishId") == choice.Id)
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
                var title = Current.Kind == "publish" ? $"{action} publish configuration" : $"{action} configuration · {Current.Label}";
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
            var recent = CommandButton("Recent operations", () => { RefreshHistory(); Edit(separate ? $"{heading} history" : "Recent project operations", history); });
            var result = WorkspaceStyle.Stack(WorkspaceStyle.Output(output), outcome);
            var tabs = availableOperations.Select((operation, index) =>
            {
                var tab = CommandButton(operation.Label, () => category.SelectedIndex = index);
                tab.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled), source: category));
                return tab;
            }).ToArray();
            var hint = WorkspaceStyle.Caption("No saved configurations.", 13);
            var selector = WorkspaceStyle.Field(items);
            void UpdateSelection()
            {
                if (category.SelectedIndex < 0) return;
                var selected = items.SelectedItem is Choice;
                var empty = IsCollection && items.ItemsSource.Count == 0;
                items.IsVisible = IsCollection && !empty;
                hint.IsVisible = empty;
                edit.IsVisible = run.IsVisible = !IsCollection || selected;
                remove.IsVisible = IsCollection && selected;
                outcome.IsVisible = false;
                output.Text = "";
            }
            edit.SetBinding(IsEnabledProperty, new Binding(nameof(IsEnabled), source: save));
            refreshSelection = UpdateSelection;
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
                    "health" => "Check health",
                    _ => Current.Label
                };
                result.IsVisible = !IsProjectCommand();
            };
            stop.IsVisible = false;
            var navigation = WorkspaceStyle.Tabs(tabs);
            var divider = WorkspaceStyle.Divider();
            divider.IsVisible = navigation.IsVisible;
            var guidance = WorkspaceStyle.Caption("PUBLISH_OUT points to the selected file or folder.", 13);
            guidance.IsVisible = operationKind == "deploy";
            Content = WorkspaceStyle.Stack(
                WorkspaceStyle.Toolbar(new Label { Text = heading, FontAttributes = FontAttributes.Bold }, recent),
                WorkspaceStyle.Section("", navigation, divider, guidance, selector, hint,
                    WorkspaceStyle.Actions(run, stop, edit, add, remove)),
                result);
        }
        category.SelectedIndex = Array.FindIndex(availableOperations, operation => operation.Kind == operationKind);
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

    private bool IsCollection => Current.Group is "envs" or "backups" or "ops" or "deploys";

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
        items.SelectedItem = choices.Find(choice => choice.Id == select);
        remove.IsVisible = IsCollection && items.SelectedItem is not null;
        remove.IsEnabled = items.SelectedItem is not null;
        refreshSelection?.Invoke();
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
                "command" or "planCommand" or "headers" => new Editor { Text = value, AutoSize = EditorAutoSizeOption.TextChanges, MinimumHeightRequest = 65 },
                _ => new Entry { Text = value }
            };
            var group = WorkspaceStyle.Field(
                field is "source" or "destDir" or "cwd" ? FolderInput((Entry)input) : input, Labels[field]);
            groups.Add(field, group);
            controls.Add(field, input);
            if (Current.Kind == "publish")
                continue;
            group.Margin = new Thickness(0, 0, 0, 12);
            group.MinimumWidthRequest = 205;
            FlexLayout.SetBasis(group, new FlexBasis(input is Editor ? 1f : .49f, true));
            form.Children.Add(group);
            if (field == "dbId" && Current.Fields.Contains("envSpec"))
                AddDatabaseVariable(settings, (Picker)input);
        }
        if (Current.Kind == "publish")
        {
            form.Children.Add(WorkspaceStyle.AdaptiveGrid([groups["name"], groups["shell"]], 205));
            form.Children.Add(groups["command"]);
            form.Children.Add(groups["cwd"]);
            form.Children.Add(groups["destDir"]);
            var outputOptions = new Grid
            {
                ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto), new(GridLength.Auto)],
                ColumnSpacing = 12
            };
            outputOptions.Add(groups["keep"]);
            outputOptions.Add(groups["zip"], 1);
            outputOptions.Add(groups["versioned"], 2);
            form.Children.Add(outputOptions);
        }
        if (controls.GetValueOrDefault("strategy") is Picker strategy)
        {
            void UpdateStrategy()
            {
                var id = (strategy.SelectedItem as Choice)?.Id;
                groups["batches"].IsVisible = id == "rolling";
                groups["canarySteps"].IsVisible = groups["canaryWait"].IsVisible = id == "canary";
            }
            strategy.SelectedIndexChanged += (_, _) => UpdateStrategy();
            UpdateStrategy();
        }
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

    private View FolderInput(Entry path)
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
        void Update() => variable.IsVisible = database.SelectedItem is Choice { Id.Length: > 0 }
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
        Update();
    }

    private Picker DeploymentInput(JsonObject data, JsonObject project, JsonObject settings)
    {
        var path = ProjectOperations.Text(settings, "artifactPath");
        var selected = path.Length > 0 ? "file:" + path : ProjectOperations.Text(settings, "publishId");
        var choices = new List<Choice> { new("", "None · Run deploy command only") };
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
        var document = field == "dbId" ? profile.ReadVault() : project;
        var group = field switch
        {
            "dbId" => "entries", "envId" => "envs", "backupId" => "backups", _ => "ops"
        };
        var choices = new List<Choice> { new("", "None") };
        foreach (var item in (document[group] as JsonArray ?? []).OfType<JsonObject>())
        {
            var id = ProjectOperations.Text(item, "id");
            if (id.Length == 0)
                continue;
            var type = ProjectOperations.Text(item, "type");
            var owner = ProjectOperations.Text(item, "projectId");
            if (field == "dbId" && (ProjectOperations.Text(item, "kind") != "db" || (owner.Length != 0 && owner != projectId)) ||
                field == "dbUpdateId" && type != "db")
                continue;
            choices.Add(new Choice(id, ProjectOperations.Text(item, field == "dbId" ? "label" : "name", id)));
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

            if (controls.ContainsKey("dbVariable"))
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
        HealthResult? healthResult = null;
        try
        {
            var vault = profile.ReadVault();
            if (operation.Kind == "health")
            {
                healthResult = await ProjectOperations.CheckAsync(settings, vault, projectId, request.Token);
                WorkspaceStyle.SetOutput(output, healthResult.ToString(), !healthResult.IsHealthy);
                status = healthResult.IsHealthy ? "ok" : "fail";
            }
            else
            {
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
                try { Record(operation, settings, started, status, artifact, healthResult, log); }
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

    private void Record(Operation operation, JsonObject settings, long started, string status, string? artifact, HealthResult? healthResult, string logText)
    {
        var data = profile.ReadProjects();
        var entries = (JsonArray)(data["history"] ??= new JsonArray());
        var log = (JsonArray)(data["runlog"] ??= new JsonArray());
        var ended = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var title = ProjectOperations.Text(settings, "name", operation.Label);
        var id = Guid.NewGuid().ToString();
        if (operation.Kind == "health" && status != "cancel")
        {
            var checks = (JsonObject)(data["checks"] ??= new JsonObject());
            var endpoint = ProjectOperations.Text(settings, "id");
            var samples = (JsonArray)(checks[endpoint] ??= new JsonArray());
            samples.Add(new JsonObject
            {
                ["t"] = ended, ["ok"] = healthResult?.IsHealthy ?? false,
                ["ms"] = healthResult?.ElapsedMilliseconds ?? 0, ["s"] = healthResult?.StatusCode ?? 0
            });
            while (samples.Count > 120)
                samples.RemoveAt(0);
        }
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
        if (history.IsLoaded) RefreshHistory();
    }

    private void RefreshHistory()
    {
        var data = profile.ReadProjects();
        var entries = (data["history"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(item => ProjectOperations.Text(item, "projectId") == projectId)
            .Where(item => Current.Kind is not ("publish" or "deploy") || ProjectOperations.Text(item, "kind") == Current.Kind)
            .Take(15);
        history.Children.Clear();
        foreach (var item in entries)
        {
            var row = new Grid { ColumnDefinitions = [new(GridLength.Star), new(GridLength.Auto)], ColumnSpacing = 12 };
            row.Add(new Label { Text = ProjectOperations.Text(item, "title") });
            row.Add(WorkspaceStyle.ResultLabel(ProjectOperations.Text(item, "status")), 1);
            history.Children.Add(row);
        }
    }

    private sealed record Operation(string Label, string Kind, string Group, string[] Fields);
    private sealed record Choice(string Id, string Name)
    {
        public override string ToString() => Name;
    }
}
