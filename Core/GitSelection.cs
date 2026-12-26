using System.Text.RegularExpressions;

namespace ProdKeeper.Core;

internal sealed class GitSelection(string root, string head, GitSelection.Change[] files)
{
    internal Change[] Files => files;

    internal sealed class Change(string path, string status, bool working = false)
    {
        internal string Status => status;
        internal string Path => path;
        internal bool Staged => !working && status[0] is not (' ' or '?');
        internal bool New => status == "??";
        internal string Label => $"{(New ? "New" : Staged ? "Staged" : "Unstaged")} · {Path}";
        internal string? Patch;
        internal string? NewBlob;
        internal string Header = "";
        internal string[] Parts = [];
        internal HashSet<int> Selected = [];
    }

    private static async Task<string> Head(string directory, CancellationToken token)
    {
        var status = await GitStatus.InvokeAsync(directory,
            ["status", "--porcelain=v2", "--branch", "-z", "--untracked-files=no"], token);
        return status.Split('\0', 2)[0]["# branch.oid ".Length..];
    }

    private static async Task<string[]> Status(string directory, CancellationToken token)
    {
        if (await GitStatus.ReadMergeAsync(directory, token) is not null)
            throw new InvalidOperationException("Finish or abort the merge first.");
        var result = await GitStatus.InvokeAsync(directory,
            ["status", "--porcelain=v1", "-z", "--no-renames", "--untracked-files=all"], token);
        var rows = result.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        if (rows.Any(row => row[..2] is "AA" or "DD" || row[..2].Contains('U')))
            throw new InvalidOperationException("Resolve conflicts before committing.");
        return rows;
    }

    internal static async Task<GitSelection> Load(string directory, CancellationToken token, bool discard = false)
    {
        var root = (await GitStatus.InvokeAsync(directory, ["rev-parse", "--show-toplevel"], token)).TrimEnd();
        var rows = await Status(root, token);
        if (rows.Length == 0)
            throw new InvalidOperationException("No changes to commit.");
        return new(root, await Head(root, token), rows.Select(r => new Change(r[3..], r[..2], discard && r[1] != ' ')).ToArray());
    }

    private Task<string> Diff(Change file, CancellationToken token, bool all = false)
    {
        if (file.New)
            return Task.FromResult("New file. Select to include the entire file.");
        List<string> args = ["diff", "--binary", "--full-index", "--no-color", "--no-renames",
            "--no-ext-diff", "--no-textconv", "--src-prefix=a/", "--dst-prefix=b/"];
        if (all && head != "(initial)")
            args.Add(head);
        else if (file.Staged)
            args.Add("--cached");
        args.AddRange(["--", ":(top,literal)" + file.Path]);
        return GitStatus.InvokeAsync(root, args.ToArray(), token);
    }

    internal async Task<string> PreviewAll(Change file, CancellationToken token)
    {
        if (file.New || head == "(initial)")
            return "The entire saved file will be included.";
        var patch = await Diff(file, token, all: true);
        return patch.Length == 0 ? "No net change from the last commit." : patch;
    }

    internal async Task Preview(Change file, CancellationToken token)
    {
        if (file.Patch is not null)
            return;
        if (file.New)
            file.NewBlob = await GitStatus.InvokeAsync(root, ["hash-object", "--", file.Path], token);
        var patch = await Diff(file, token);
        if (patch.Length == 0)
            throw new InvalidOperationException("No changes available. Reopen the dialog to refresh.");
        var parts = Regex.Split(patch, "(?m)(?=^@@ )");
        // File creation, removal and mode changes must be applied as a unit.
        if (parts.Length > 2 && !Regex.IsMatch(parts[0], "(?m)^(new file|deleted file|old mode|new mode) "))
        {
            file.Header = parts[0];
            file.Parts = parts[1..];
        }
        else
            file.Parts = [patch];
        file.Patch = patch;
    }

    internal async Task Discard(Change file, int? part, CancellationToken token)
    {
        var rows = await Status(root, token);
        if (file.Patch == null || !rows.Contains($"{file.Status} {file.Path}") ||
            await Head(root, token) != head || await Diff(file, token) != file.Patch)
            throw new InvalidOperationException("Changes have moved. Review the file again.");
        if (file.New)
        {
            var path = Path.Combine(root, file.Path);
            if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) ||
                await GitStatus.InvokeAsync(root, ["hash-object", "--", file.Path], token) != file.NewBlob)
                throw new InvalidOperationException("The file changed or is not a regular file.");
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            return;
        }
        var patch = part is int i ? file.Header + file.Parts[i] : file.Patch;
        List<string> args = ["apply", "--reverse", "--whitespace=nowarn"];
        if (file.Staged) args.Add("--index");
        args.Add("-");
        await GitStatus.InvokeAsync(root, args.ToArray(), token, input: patch);
    }

    internal async Task Commit(string message, CancellationToken token, bool all = false)
    {
        var chosen = all ? files : files.Where(f => f.Selected.Count > 0).ToArray();
        if (chosen.Length == 0 || string.IsNullOrWhiteSpace(message))
            throw new InvalidOperationException("Select changes and enter a commit message.");
        var rows = await Status(root, token);
        if (all && !rows.SequenceEqual(files.Select(f => $"{f.Status} {f.Path}")))
            throw new InvalidOperationException("The file list has changed. Reopen the dialog to review it.");
        if (await Head(root, token) != head)
            throw new InvalidOperationException("HEAD changed. Reopen the dialog.");
        var index = Path.Combine(Path.GetTempPath(), $"prodkeeper-{Guid.NewGuid():N}.index");
        try
        {
            await GitStatus.InvokeAsync(root, ["read-tree", head == "(initial)" ? "--empty" : head], token, index: index);
            if (all)
            {
                // Stage only paths shown in the dialog, without touching the user's index.
                var listed = chosen.Select(f => ":(top,literal)" + f.Path).Distinct();
                await GitStatus.InvokeAsync(root, ["add", "-A", "--pathspec-from-file=-", "--pathspec-file-nul"],
                    token, index: index, input: string.Join('\0', listed) + "\0");
            }
            else
            {
                foreach (var file in chosen)
                {
                    var row = rows.FirstOrDefault(r => r[3..] == file.Path);
                    if (row is null || row[..2] != file.Status || await Diff(file, token) != file.Patch)
                        throw new InvalidOperationException($"{file.Path} changed. Reopen the dialog.");
                    if (file.New)
                    {
                        await GitStatus.InvokeAsync(root, ["add", "--", ":(top,literal)" + file.Path], token, index: index);
                        var blob = await GitStatus.InvokeAsync(root, ["rev-parse", "--verify", ":" + file.Path], token, index: index);
                        if (blob != file.NewBlob)
                            throw new InvalidOperationException($"{file.Path} changed. Reopen the dialog.");
                    }
                    else
                    {
                        var patch = file.Header + string.Concat(file.Selected.Order().Select(i => file.Parts[i]));
                        await GitStatus.InvokeAsync(root, ["apply", "--cached", "--whitespace=nowarn", "-"],
                            token, index: index, input: patch);
                    }
                }
            }
            if (await Head(root, token) != head || await GitStatus.ReadMergeAsync(root, token) is not null)
                throw new InvalidOperationException("Repository changed. Reopen the dialog.");
            token.ThrowIfCancellationRequested();
            await GitStatus.InvokeAsync(root, ["commit", "-F", "-"], CancellationToken.None,
                index: index, input: message);
            // Already staged files retain the unselected hunks in the real index.
            var paths = chosen.Where(f => all || !f.Staged).Select(f => ":(top,literal)" + f.Path).Distinct().ToArray();
            try
            {
                if (paths.Length == 0)
                    return;
                await GitStatus.InvokeAsync(root, ["reset", "-q", "HEAD", "--pathspec-from-file=-", "--pathspec-file-nul"],
                    CancellationToken.None, input: string.Join('\0', paths) + "\0");
            }
            catch (Exception error)
            {
                throw new InvalidOperationException("Commit created. Check staged changes before continuing. " + error.Message, error);
            }
        }
        finally
        {
            File.Delete(index);
            File.Delete(index + ".lock");
        }
    }
}
