using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ProdKeeper.Core;

namespace ProdKeeper;

public sealed class FeatureFlagsPage : WorkspaceView
{
    private static readonly string[] Kinds = ["bool", "rollout", "ab"];
    private readonly EncryptedProfile profile;
    private readonly string projectId;
    private readonly Picker flags = new() { Title = "Feature flag" };
    private readonly Picker environments = new() { Title = "Environment" };
    private readonly Entry key = new();
    private readonly Entry description = new();
    private readonly Picker kind = new() { Title = "Flag type", ItemsSource = new[] { "On / off", "Gradual rollout", "A/B test" } };
    private readonly Switch enabled = new();
    private readonly Entry percent = new() { Keyboard = Keyboard.Numeric };
    private readonly Entry variants = new() { Placeholder = "control:50,new:50" };
    private readonly Entry path = new() { Placeholder = "config/flags.{env}.json" };

    public FeatureFlagsPage(ContentPage host, EncryptedProfile profile, string projectId) : base(host)
    {
        this.profile = profile;
        this.projectId = projectId;
        var project = Project(profile.ReadProjects());
        path.Text = ProjectOperations.Text(project, "flagsFile");
        environments.ItemsSource = FeatureFlags.Environments(project).Select(env =>
            new Choice(ProjectOperations.Text(env, "id"), ProjectOperations.Text(env, "name", ProjectOperations.Text(env, "url")))).ToList();
        environments.SelectedIndex = 0;
        flags.SelectedIndexChanged += (_, _) => RefreshForm();
        environments.SelectedIndexChanged += (_, _) => RefreshRollout();
        RefreshFlags();

        var save = Button("Save flag", (_, _) => Save());
        var editor = WorkspaceStyle.Stack(WorkspaceStyle.Field(key, "Flag key"), WorkspaceStyle.Field(description, "Description"),
            WorkspaceStyle.Field(kind), WorkspaceStyle.Field(variants, "Variants"), WorkspaceStyle.Field(environments),
            WorkspaceStyle.Actions(new Label { Text = "Enabled" }, enabled), WorkspaceStyle.Field(percent, "Rollout percentage"), WorkspaceStyle.DialogAction(save));
        var export = WorkspaceStyle.Stack(WorkspaceStyle.Field(path, "Output file path"), WorkspaceStyle.DialogAction(Button("Write JSON files", Write)));
        void OpenFlag(bool create)
        {
            var previous = flags.SelectedItem;
            var previousEnvironment = environments.SelectedIndex;
            if (create) flags.SelectedIndex = -1;
            RefreshForm();
            Edit(flags.SelectedItem is null ? "New flag" : "Edit flag", editor, () =>
            {
                flags.SelectedItem = previous;
                environments.SelectedIndex = previousEnvironment;
            });
        }
        var edit = CommandButton("Edit flag", () => OpenFlag(false));
        var delete = Button("Delete flag", Delete);
        void UpdateActions() => edit.IsEnabled = delete.IsEnabled = flags.SelectedItem is not null;
        flags.SelectedIndexChanged += (_, _) => UpdateActions();
        UpdateActions();
        Content = WorkspaceStyle.Stack(
            WorkspaceStyle.Section("Flag configuration", WorkspaceStyle.Field(flags), WorkspaceStyle.Actions(
                CommandButton("New flag", () => OpenFlag(true)), edit, delete,
                CommandButton("JSON output", () =>
                {
                    var saved = path.Text;
                    Edit("JSON output", export, () => path.Text = saved);
                }))));
    }

    private static Button Button(string label, EventHandler handler)
    {
        var button = new Button { Text = label };
        button.Clicked += handler;
        return button;
    }

    private JsonObject Project(JsonObject data) =>
        data["projects"]!.AsArray().OfType<JsonObject>().First(item => ProjectOperations.Text(item, "id") == projectId);

    private JsonObject? SelectedFlag(JsonObject project) =>
        (project["flags"] as JsonArray ?? []).OfType<JsonObject>()
            .FirstOrDefault(flag => ProjectOperations.Text(flag, "id") == (flags.SelectedItem as Choice)?.Id);

    private void RefreshFlags(string? selected = null)
    {
        var list = (Project(profile.ReadProjects())["flags"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(flag => new Choice(ProjectOperations.Text(flag, "id"), ProjectOperations.Text(flag, "key"))).ToList();
        flags.ItemsSource = list;
        flags.SelectedItem = list.Find(flag => flag.Id == selected);
        RefreshForm();
    }

    private void RefreshForm()
    {
        var flag = SelectedFlag(Project(profile.ReadProjects())) ?? new JsonObject();
        key.Text = ProjectOperations.Text(flag, "key");
        description.Text = ProjectOperations.Text(flag, "desc");
        kind.SelectedIndex = Math.Max(0, Array.IndexOf(Kinds, ProjectOperations.Text(flag, "kind")));
        variants.Text = ProjectOperations.Text(flag, "variants", "control:50,new:50");
        RefreshRollout();
    }

    private void RefreshRollout()
    {
        var flag = SelectedFlag(Project(profile.ReadProjects())) ?? new JsonObject();
        var environment = (environments.SelectedItem as Choice)?.Id ?? "default";
        var state = flag["env"]?[environment];
        enabled.IsToggled = (bool?)state?["on"] ?? false;
        percent.Text = ((int?)state?["pct"] ?? 100).ToString();
    }

    private void Save()
    {
        FormError.Text = "";
        try
        {
            var name = key.Text?.Trim() ?? "";
            if (!Regex.IsMatch(name, @"^[A-Za-z0-9_.-]+$"))
            {
                WorkspaceStyle.FieldError(key, "Use letters, numbers, dots, underscores, and hyphens for the key.");
                return;
            }
            if (!int.TryParse(percent.Text, out var rollout) || rollout is < 0 or > 100)
            {
                WorkspaceStyle.FieldError(percent, "Enter a rollout percentage from 0 to 100.");
                return;
            }
            var type = Kinds[Math.Max(0, kind.SelectedIndex)];
            if (type == "ab")
            {
                try { _ = FeatureFlags.Variants(variants.Text ?? ""); }
                catch (ArgumentException error) { WorkspaceStyle.FieldError(variants, error.Message); return; }
            }
            var data = profile.ReadProjects();
            var project = Project(data);
            var collection = (JsonArray)(project["flags"] ??= new JsonArray());
            var flag = SelectedFlag(project);
            if (collection.OfType<JsonObject>().Any(item => item != flag && ProjectOperations.Text(item, "key") == name))
            {
                WorkspaceStyle.FieldError(key, "A flag with this key already exists.");
                return;
            }
            if (flag is null)
            {
                flag = new JsonObject { ["id"] = Guid.NewGuid().ToString() };
                collection.Add(flag);
            }
            flag["key"] = name;
            flag["desc"] = description.Text?.Trim() ?? "";
            flag["kind"] = type;
            flag["variants"] = variants.Text?.Trim() ?? "";
            var states = (JsonObject)(flag["env"] ??= new JsonObject());
            states[(environments.SelectedItem as Choice)?.Id ?? "default"] = new JsonObject { ["on"] = enabled.IsToggled, ["pct"] = rollout };
            profile.SaveProjects(data);
            RefreshFlags(ProjectOperations.Text(flag, "id"));
            FinishEdit();
        }
        catch (Exception error) { ShowError(error); }
    }

    private async void Delete(object? sender, EventArgs e)
    {
        if (flags.SelectedItem is not Choice choice ||
            !await Host.DisplayAlertAsync("Delete feature flag", $"Delete {choice.Name}?", "Delete", "Cancel"))
            return;
        try
        {
            var data = profile.ReadProjects();
            var project = Project(data);
            var flag = (project["flags"] as JsonArray ?? []).OfType<JsonObject>()
                .FirstOrDefault(item => ProjectOperations.Text(item, "id") == choice.Id);
            if (flag is not null)
                project["flags"]!.AsArray().Remove(flag);
            profile.SaveProjects(data);
            RefreshFlags();
        }
        catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
    }

    private async void Write(object? sender, EventArgs e)
    {
        try
        {
            var pattern = path.Text?.Trim() ?? "";
            var files = FeatureFlags.BuildFiles(Project(profile.ReadProjects()), pattern);
            if (!await Host.DisplayAlertAsync("Write feature flags", string.Join("\n", files.Keys), "Write files", "Cancel"))
                return;
            var data = profile.ReadProjects();
            files = FeatureFlags.BuildFiles(Project(data), pattern);
            FeatureFlags.WriteFiles(files);
            Project(data)["flagsFile"] = pattern;
            profile.SaveProjects(data);
            FinishEdit();
        }
        catch (ArgumentException error) { WorkspaceStyle.FieldError(path, error.Message); }
        catch (Exception error) { ShowError(error); }
    }

    private sealed record Choice(string Id, string Name)
    {
        public override string ToString() => Name;
    }
}
