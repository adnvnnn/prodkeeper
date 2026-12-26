using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ProdKeeper.Core;

namespace ProdKeeper;

public sealed class FeatureFlagsPage : WorkspaceView
{
    private static readonly string[] Kinds = ["bool", "rollout", "ab"];
    private readonly EncryptedProfile profile;
    private readonly string projectId;
    private readonly VerticalStackLayout rows = new() { Spacing = 12 };
    private readonly Dictionary<string, (bool On, string Percent)> drafts = [];
    private string? currentEnvironment;
    private Choice? selected;
    private readonly View editor;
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
        environments.SelectedIndexChanged += (_, _) =>
        {
            RememberEnvironment();
            RefreshRollout();
        };
        var weights = WorkspaceStyle.Field(variants, "Variants");
        var percentage = WorkspaceStyle.Field(percent, "Rollout percentage");
        void UpdateFields()
        {
            weights.IsVisible = kind.SelectedIndex == 2;
            percentage.IsVisible = kind.SelectedIndex == 1;
            if (!weights.IsVisible) WorkspaceStyle.ClearFieldError(variants);
            if (!percentage.IsVisible) WorkspaceStyle.ClearFieldError(percent);
        }
        kind.SelectedIndexChanged += (_, _) => UpdateFields();
        kind.SelectedIndex = 0;
        UpdateFields();
        editor = WorkspaceStyle.Stack(WorkspaceStyle.Field(key, "Flag key"), WorkspaceStyle.Field(description, "Description"),
            WorkspaceStyle.Field(kind), weights, WorkspaceStyle.Divider(), WorkspaceStyle.Field(environments),
            WorkspaceStyle.Actions(new Label { Text = "Enabled" }, enabled), percentage,
            EditorFooter(Button("Save flag", (_, _) => Save())));
        var export = WorkspaceStyle.Stack(WorkspaceStyle.Field(path, "Output file path"), EditorFooter(Button("Write JSON files", Write)));
        var create = CommandButton("+ New flag", () => OpenFlag(null));
        create.Style = WorkspaceStyle.Get("PrimaryButton");
        var json = CommandButton("JSON output", () =>
        {
            var saved = path.Text;
            Edit("JSON output", export, () => path.Text = saved);
        });
        Content = WorkspaceStyle.Stack(WorkspaceStyle.Toolbar(
            new Label { Text = "Feature flags", FontAttributes = FontAttributes.Bold },
            WorkspaceStyle.Actions(json, create)), rows);
        RefreshFlags();
    }

    private void OpenFlag(Choice? choice)
    {
        selected = choice;
        drafts.Clear();
        currentEnvironment = null;
        RefreshForm();
        Edit(choice is null ? "New flag" : "Edit flag", editor);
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
            .FirstOrDefault(flag => ProjectOperations.Text(flag, "id") == selected?.Id);

    private void RefreshFlags()
    {
        rows.Children.Clear();
        var project = Project(profile.ReadProjects());
        foreach (var flag in (project["flags"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var choice = new Choice(ProjectOperations.Text(flag, "id"), ProjectOperations.Text(flag, "key"));
            var type = Math.Max(0, Array.IndexOf(Kinds, ProjectOperations.Text(flag, "kind")));
            var info = new VerticalStackLayout { Spacing = 4 };
            info.Add(new Label { Text = choice.Name, FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.CharacterWrap });
            info.Add(WorkspaceStyle.Caption(kind.ItemsSource[type]?.ToString() ?? ""));
            var desc = ProjectOperations.Text(flag, "desc");
            if (desc.Length > 0) info.Add(new Label { Text = desc });
            var delete = Button("Delete", async (_, _) => await Delete(choice));
            delete.Style = WorkspaceStyle.Get("DangerButton");
            var controls = WorkspaceStyle.Actions(CommandButton("Edit", () => OpenFlag(choice)), delete);
            var states = new List<View>();
            foreach (var env in environments.ItemsSource.Cast<Choice>())
            {
                var state = flag["env"]?[env.Id];
                var on = (bool?)state?["on"] ?? false;
                var status = on ? "On" : "Off";
                if (on && type == 1) status += $" · {(int?)state?["pct"] ?? 100}%";
                states.Add(WorkspaceStyle.ResultLabel(on ? "ok" : "cancel", $"{env.Name} · {status}"));
            }
            rows.Add(WorkspaceStyle.Section("", WorkspaceStyle.Toolbar(info, controls, embedded: true),
                WorkspaceStyle.Divider(), WorkspaceStyle.AdaptiveGrid(states, 160)));
        }
        if (rows.Children.Count == 0)
            rows.Add(WorkspaceStyle.Section("No feature flags yet", WorkspaceStyle.Caption("Select New flag to create your first flag.")));
    }

    private void RememberEnvironment()
    {
        if (currentEnvironment is not null)
            drafts[currentEnvironment] = (enabled.IsToggled, percent.Text ?? "");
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
        currentEnvironment = environment;
        if (drafts.TryGetValue(environment, out var draft))
        {
            enabled.IsToggled = draft.On;
            percent.Text = draft.Percent;
            return;
        }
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
            RememberEnvironment();
            var type = Kinds[Math.Max(0, kind.SelectedIndex)];
            if (type == "rollout")
            {
                foreach (var (id, draft) in drafts.ToArray())
                {
                    if (int.TryParse(draft.Percent, out var value) && value is >= 0 and <= 100) continue;
                    environments.SelectedItem = environments.ItemsSource.Cast<Choice>().First(env => env.Id == id);
                    WorkspaceStyle.FieldError(percent, "Enter a rollout percentage from 0 to 100.");
                    return;
                }
            }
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
            foreach (var (id, draft) in drafts)
            {
                var rollout = type == "rollout" ? int.Parse(draft.Percent) : (int?)states[id]?["pct"] ?? 100;
                states[id] = new JsonObject { ["on"] = draft.On, ["pct"] = rollout };
            }
            profile.SaveProjects(data);
            RefreshFlags();
            FinishEdit();
            ((MainPage)Host).ShowToast("Flag saved", "ok");
        }
        catch (Exception error) { ShowError(error); }
    }

    private async Task Delete(Choice choice)
    {
        if (!await ShowAlertAsync("Delete feature flag", $"Delete {choice.Name}?", "Delete", "Cancel"))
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
            ((MainPage)Host).ShowToast("Flag deleted", "ok");
        }
        catch (Exception error) { ((MainPage)Host).ShowToast(error.Message, "fail"); }
    }

    private async void Write(object? sender, EventArgs e)
    {
        try
        {
            var pattern = path.Text?.Trim() ?? "";
            var files = FeatureFlags.BuildFiles(Project(profile.ReadProjects()), pattern);
            if (!await ShowAlertAsync("Write feature flags", string.Join("\n", files.Keys), "Write files", "Cancel"))
                return;
            var data = profile.ReadProjects();
            files = FeatureFlags.BuildFiles(Project(data), pattern);
            FeatureFlags.WriteFiles(files);
            Project(data)["flagsFile"] = pattern;
            profile.SaveProjects(data);
            FinishEdit();
            ((MainPage)Host).ShowToast("JSON files written", "ok");
        }
        catch (ArgumentException error) { WorkspaceStyle.FieldError(path, error.Message); }
        catch (Exception error) { ShowError(error); }
    }

    private sealed record Choice(string Id, string Name)
    {
        public override string ToString() => Name;
    }
}
