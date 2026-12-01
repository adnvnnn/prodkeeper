using System.Text.Json.Nodes;
using ProdKeeper.Core;

namespace ProdKeeper;

public partial class MainPage : ContentPage
{
    private readonly EncryptedProfile profile;
    private CancellationTokenSource? gitRequest;
    private static readonly string[] VaultKinds = ["server", "db", "api", "env", "web", "other"];
    private static readonly string[] TaskStates = ["backlog", "todo", "doing", "done"];

    public MainPage(EncryptedProfile profile)
    {
        InitializeComponent();
        this.profile = profile;
        VaultKind.ItemsSource = new[] { "Server / SSH", "Database", "API key / token", "Environment variable", "Panel / website", "Other" };
        VaultKind.SelectedIndex = VaultKinds.Length - 1;
        TaskStatus.ItemsSource = new[] { "Backlog", "To do", "In progress", "Done" };
        Refresh();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (profile.IsUnlocked && Projects.SelectedItem is Choice choice)
        {
            var project = Find(profile.ReadProjects(), "projects", choice);
            if (project is not null)
            {
                var selected = (Tasks.SelectedItem as Choice)?.Id;
                var choices = Choices(project, "tasks", "title");
                Tasks.ItemsSource = choices;
                Tasks.SelectedItem = choices.Find(task => task.Id == selected);
            }
        }
    }

    private void Refresh()
    {
        var unlocked = profile.IsUnlocked;
        LoginPanel.IsVisible = !unlocked;
        WorkspacePanel.IsVisible = unlocked;
        LockButton.IsVisible = unlocked;
        LoginTitle.Text = profile.Exists ? "Unlock ProdKeeper" : "Set up ProdKeeper";
        OpenButton.Text = profile.Exists ? "Unlock" : "Create profile";
        ConfirmPassword.IsVisible = ImportButton.IsVisible = !profile.Exists;
        TaskPanel.IsVisible = false;
        Tasks.ItemsSource = null;
        if (!unlocked)
            TaskTitle.Text = "";
        Projects.ItemsSource = unlocked ? Choices(profile.ReadProjects(), "projects", "name") : null;
        VaultEntries.ItemsSource = unlocked ? Choices(profile.ReadVault(), "entries", "label") : null;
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

    private async void OnOpenProfile(object? sender, EventArgs e)
    {
        await OpenAsync(async password =>
        {
            if (profile.Exists)
                await Task.Run(() => profile.Unlock(password));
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

    private async Task OpenAsync(Func<string, Task> action)
    {
        LoginPanel.IsEnabled = false;
        Status.Text = "";
        try
        {
            var password = Password.Text ?? "";
            if (password.Length == 0)
                throw new ArgumentException("Enter the master password.");
            await action(password);
            Refresh();
        }
        catch (Exception error) { Status.Text = error.Message; }
        finally
        {
            Password.Text = ConfirmPassword.Text = "";
            LoginPanel.IsEnabled = true;
        }
    }

    private void OnLock(object? sender, EventArgs e)
    {
        gitRequest?.Cancel();
        profile.Dispose();
        Refresh();
        ProjectName.Text = Repository.Text = GitOutput.Text = VaultLabel.Text = VaultSecret.Text = Status.Text = "";
    }

    private static JsonObject? Find(JsonObject document, string field, object? selected) =>
        selected is Choice choice && document[field] is JsonArray array
            ? array.OfType<JsonObject>().FirstOrDefault(item => (string?)item["id"] == choice.Id)
            : null;

    private void OnProjectSelected(object? sender, EventArgs e)
    {
        if (!profile.IsUnlocked)
            return;
        var item = Find(profile.ReadProjects(), "projects", Projects.SelectedItem);
        ProjectName.Text = (string?)item?["name"] ?? "";
        Repository.Text = (string?)item?["repoPath"] ?? "";
        TaskPanel.IsVisible = item is not null;
        Tasks.ItemsSource = item is null ? null : Choices(item, "tasks", "title");
        OnNewTask(sender, e);
    }

    private void OnTaskSelected(object? sender, EventArgs e)
    {
        if (!profile.IsUnlocked)
            return;
        var project = Find(profile.ReadProjects(), "projects", Projects.SelectedItem);
        var task = project is null ? null : Find(project, "tasks", Tasks.SelectedItem);
        TaskTitle.Text = (string?)task?["title"] ?? "";
        TaskStatus.SelectedIndex = task is null ? 0 : Array.IndexOf(TaskStates, (string?)task["status"]);
    }

    private void OnNewTask(object? sender, EventArgs e)
    {
        Tasks.SelectedIndex = -1;
        TaskTitle.Text = "";
        TaskStatus.SelectedIndex = 0;
    }

    private void OnSaveTask(object? sender, EventArgs e)
    {
        try
        {
            var title = TaskTitle.Text?.Trim();
            if (string.IsNullOrEmpty(title) || TaskStatus.SelectedIndex < 0)
                throw new ArgumentException("Enter a task title and choose a status.");
            var document = profile.ReadProjects();
            var project = Find(document, "projects", Projects.SelectedItem);
            if (project is null)
                return;
            var items = (JsonArray)(project["tasks"] ??= new JsonArray());
            var task = Find(project, "tasks", Tasks.SelectedItem);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (task is null)
            {
                var number = (int?)project["taskSeq"] ?? 0;
                foreach (var existing in items.OfType<JsonObject>())
                    number = Math.Max(number, (int?)existing["num"] ?? 0);
                project["taskSeq"] = ++number;
                task = new JsonObject
                {
                    ["id"] = Guid.NewGuid().ToString(), ["num"] = number,
                    ["createdAt"] = now, ["priority"] = 1, ["estimate"] = 0,
                    ["sprintId"] = "", ["branch"] = "", ["branchAt"] = 0
                };
                items.Add(task);
            }

            var state = TaskStates[TaskStatus.SelectedIndex];
            if (state == "doing" && (long?)task["startedAt"] is null or 0)
                task["startedAt"] = now;
            if (state != "doing")
                task["blocked"] = false;
            if (state != "done")
                task["doneAt"] = null;
            else if ((long?)task["doneAt"] is null or 0)
                task["doneAt"] = now;
            task["title"] = title;
            task["status"] = state;
            profile.SaveProjects(document);
            var choices = Choices(project, "tasks", "title");
            Tasks.ItemsSource = choices;
            Tasks.SelectedItem = choices.Find(choice => choice.Id == (string?)task["id"]);
            Status.Text = "Saved.";
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private void OnVaultSelected(object? sender, EventArgs e)
    {
        VaultLabel.Text = (VaultEntries.SelectedItem as Choice)?.Label ?? "";
        var selected = profile.IsUnlocked ? Find(profile.ReadVault(), "entries", VaultEntries.SelectedItem) : null;
        var kind = Array.IndexOf(VaultKinds, (string?)selected?["kind"]);
        VaultKind.SelectedIndex = kind < 0 ? VaultKinds.Length - 1 : kind;
        VaultSecret.Text = "";
    }

    private void OnNewProject(object? sender, EventArgs e)
    {
        Projects.SelectedIndex = -1;
        ProjectName.Text = Repository.Text = GitOutput.Text = "";
    }
    private void OnNewVault(object? sender, EventArgs e)
    {
        VaultEntries.SelectedIndex = -1;
        VaultLabel.Text = VaultSecret.Text = "";
        VaultKind.SelectedIndex = VaultKinds.Length - 1;
    }

    private void OnSaveProject(object? sender, EventArgs e) => SaveEntry(
        Projects, profile.ReadProjects, profile.SaveProjects, "projects", "name", ProjectName.Text,
        item => item["repoPath"] = Repository.Text?.Trim() ?? "");

    private void OnSaveVault(object? sender, EventArgs e) => SaveEntry(
        VaultEntries, profile.ReadVault, profile.SaveVault, "entries", "label", VaultLabel.Text,
        item =>
        {
            item["kind"] = VaultKind.SelectedIndex < 0 ? "other" : VaultKinds[VaultKind.SelectedIndex];
            item["projectId"] ??= "";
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
            var item = Find(document, field, picker.SelectedItem);
            if (item is null)
            {
                item = new JsonObject { ["id"] = Guid.NewGuid().ToString() };
                items.Add(item);
            }

            item[label] = title.Trim();
            update(item);
            save(document);
            var choices = Choices(document, field, label);
            picker.ItemsSource = choices;
            picker.SelectedItem = choices.Find(choice => choice.Id == (string?)item["id"]);
            Status.Text = "Saved.";
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private async void OnRevealVault(object? sender, EventArgs e)
    {
        try
        {
            var secret = (string?)Find(profile.ReadVault(), "entries", VaultEntries.SelectedItem)?["secret"];
            if (!string.IsNullOrEmpty(secret))
                await DisplayAlertAsync("Vault secret", secret, "Close");
        }
        catch (Exception error) { Status.Text = error.Message; }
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
            document["entries"]!.AsArray().Remove(item);
            profile.SaveVault(document);
            VaultEntries.ItemsSource = Choices(document, "entries", "label");
            Status.Text = "Deleted.";
        }
        catch (Exception error) { Status.Text = error.Message; }
    }

    private async void OnSprints(object? sender, EventArgs e)
    {
        if (Projects.SelectedItem is Choice choice)
        {
            await Navigation.PushAsync(new SprintsPage(profile, choice.Id));
        }
    }

    private async void OnReports(object? sender, EventArgs e) =>
        await Navigation.PushAsync(new ReportsPage(profile));

    private async void OnFeatureFlags(object? sender, EventArgs e)
    {
        if (Projects.SelectedItem is Choice choice)
            await Navigation.PushAsync(new FeatureFlagsPage(profile, choice.Id));
        else
            Status.Text = "Select a project first.";
    }

    private async void OnGitHub(object? sender, EventArgs e)
    {
        if (Projects.SelectedItem is Choice choice)
            await Navigation.PushAsync(new GitHubPage(profile, choice.Id));
        else
            Status.Text = "Select a project first.";
    }

    private async void OnProjectOperations(object? sender, EventArgs e)
    {
        if (Projects.SelectedItem is Choice choice)
            await Navigation.PushAsync(new ProjectOperationsPage(profile, choice.Id));
        else
            Status.Text = "Select a project first.";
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

    private async void OnGitOperations(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(Repository.Text))
        {
            Status.Text = "Enter a repository path first.";
            return;
        }
        await Navigation.PushAsync(new GitPage(Repository.Text.Trim()));
    }

    private async void OnGitStatus(object? sender, EventArgs e)
    {
        gitRequest?.Cancel();
        using var request = new CancellationTokenSource();
        gitRequest = request;
        try
        {
            var result = await GitStatus.ReadAsync(Repository.Text ?? "", request.Token);
            if (!request.IsCancellationRequested)
                GitOutput.Text = result;
        }
        catch (Exception error)
        {
            if (!request.IsCancellationRequested)
                GitOutput.Text = error is OperationCanceledException ? "Git status timed out." : error.Message;
        }
        finally
        {
            if (gitRequest == request)
                gitRequest = null;
        }
    }
}
