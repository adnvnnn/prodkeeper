using ProdKeeper.Core;
using static ProdKeeper.WorkspaceStyle;

namespace ProdKeeper;

public sealed partial class GitPage
{
    private async Task Discard()
    {
        var selection = await GitSelection.Load(directory, default, discard: true);
        if (!IsLoaded || Page.EditorVisible) return;
        var files = new Picker { ItemsSource = selection.Files.Select(f => f.Label).ToArray() };
        var range = new Picker { IsVisible = false };
        var preview = new VerticalStackLayout();
        var hint = Caption("");
        var submit = new Button { Text = "Discard", IsEnabled = false };
        var footer = EditorFooter(submit);
        submit.Style = Get("DialogDelete");
        GitSelection.Change? current = null;
        var closed = false;
        var request = 0;
        void Display()
        {
            preview.Clear();
            if (current == null || range.SelectedIndex < 0) return;
            var patch = range.SelectedIndex == 0 ? current.Patch! : current.Parts[range.SelectedIndex - 1];
            preview.Add(DiffPreview(current.New ? "This untracked file will be moved to the Recycle Bin." : patch));
        }
        range.SelectedIndexChanged += (_, _) => Display();
        files.SelectedIndexChanged += async (_, _) =>
        {
            var version = ++request;
            current = null;
            submit.IsEnabled = false;
            range.IsVisible = false;
            preview.Clear();
            FormError.Text = hint.Text = "";
            if (files.SelectedIndex < 0) return;
            var file = selection.Files[files.SelectedIndex];
            try
            {
                await selection.Preview(file, default);
                if (closed || version != request) return;
                hint.Text = file.Staged ? "This affects the staged version and the working file."
                    : file.New ? "Untracked file" : "Only unstaged edits will be removed. Staged changes are kept.";
                range.ItemsSource = new[] { "Entire file" }.Concat(Enumerable.Range(1, file.Parts.Length)
                    .Select(i => $"Change {i} of {file.Parts.Length}")).ToArray();
                range.IsVisible = file.Parts.Length > 1;
                range.SelectedIndex = 0;
                current = file;
                Display();
                submit.IsEnabled = true;
            }
            catch (Exception error) { if (!closed && version == request) ShowError(error); }
        };
        submit.Clicked += async (_, _) =>
        {
            if (current is not { } file || range.SelectedIndex < 0) return;
            int? part = range.SelectedIndex == 0 ? null : range.SelectedIndex - 1;
            var question = file.New ? $"Move {file.Path} to the Recycle Bin?" :
                $"Discard {(part == null ? "all displayed changes" : $"change {part + 1}")} in {file.Path}? This cannot be undone.";
            if (!await ShowAlertAsync("Discard changes", question, "Discard", "Cancel") || closed || !IsLoaded) return;
            FinishEdit();
            await Execute("Discard changes", "", false, work: async token =>
            {
                await selection.Discard(file, part, token);
                return $"Discarded changes in {file.Path}.";
            });
        };
        Edit("Discard changes", Stack(Field(files, "Changed file"), Field(range, "Changes to discard"),
            hint, Panel(new ScrollView { Content = preview, HeightRequest = 210 }, new Thickness(10), true), footer),
            () => closed = true);
        files.SelectedIndex = 0;
    }

    private Task ResolveConflicts()
    {
        if (conflicts.SelectedItem is not string file) return Task.CompletedTask;
        var document = new GitConflict(mergeRoot, file);
        var body = new VerticalStackLayout { Spacing = 12 };
        var choices = new List<Picker>();
        foreach (var block in document.Blocks)
        {
            var resolution = new Picker { ItemsSource = new[] { "Current", "Incoming", "Both (current first)" } };
            choices.Add(resolution);
            body.Add(Field(resolution, $"Conflict {choices.Count} of {document.Blocks.Count}"));
            foreach (var (title, code) in new[] { ("Current", block.Current), ("Incoming", block.Incoming) })
            {
                body.Add(Caption(title, 13));
                body.Add(Output(new Label { FontFamily = "Consolas", Text = code.Length == 0 ? "(empty)" : code.TrimEnd('\r','\n') }, true));
            }
        }
        var save = new Button { Text = "Save & mark resolved" };
        save.Clicked += async (_, _) =>
        {
            var missing = choices.FirstOrDefault(c => c.SelectedIndex < 0);
            if (missing != null) { FieldError(missing, "Choose which lines to keep."); return; }
            if (!await ShowAlertAsync("Resolve conflicts", $"Replace conflict markers in {file} and stage the entire file?", "Save & stage", "Cancel") || !IsLoaded) return;
            Page.SetEditorBusy(true);
            try
            {
                var state = await GitStatus.ReadMergeAsync(directory, default);
                if (state == null || state.Operation != operation || !state.Conflicts.Contains(file))
                    throw new InvalidOperationException("The conflict changed. Refresh Status.");
                document.Save(choices.Select(c => c.SelectedIndex).ToArray());
            }
            catch (Exception error) { ShowError(error); return; }
            finally { Page.SetEditorBusy(false); }
            FinishEdit();
            await Execute("Mark resolved", file, false);
        };
        Edit("Resolve conflicts", Stack(Caption(file, 13), body, EditorFooter(save)));
        return Task.CompletedTask;
    }
}
