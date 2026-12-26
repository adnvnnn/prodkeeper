using System.Diagnostics;

namespace ProdKeeper.Core;

public static class GitStatus
{
    internal sealed record MergeState(string Root, string[] Conflicts, string Operation);

    internal static async Task<MergeState?> ReadMergeAsync(string directory, CancellationToken token)
    {
        // Ask Git for the worktree-specific path, including for linked worktrees.
        var paths = (await RunAsync(directory, "Merge paths", "", token)).TrimEnd().Split('\n');
        var operations = new[] { "Merge", "Cherry-pick", "Revert", "Rebase", "Rebase" };
        var operation = paths.Skip(1).Select((p, i) => (Path: Path.GetFullPath(p.TrimEnd('\r'), Path.GetFullPath(directory)), i))
            .Where(p => File.Exists(p.Path) || Directory.Exists(p.Path))
            .Select(p => operations[p.i]).FirstOrDefault();
        if (operation is null && (await InvokeAsync(directory, ["ls-files", "-u", "--full-name", "--", ":(top)**"], token)).Length == 0)
            return null;
        var root = paths[0].TrimEnd('\r');
        var files = await RunAsync(root, "Conflicts", "", token);
        return new(root, files.Split('\0', StringSplitOptions.RemoveEmptyEntries), operation ?? "Conflict");
    }

    public static Task<string> ReadAsync(string directory, CancellationToken cancellationToken) =>
        RunAsync(directory, "Status", "", cancellationToken);

    internal static string? ReferenceError(string value) =>
        value.Length is 0 or > 199 || value.StartsWith('-') || value.Contains("..") ||
        !System.Text.RegularExpressions.Regex.IsMatch(value, @"^[A-Za-z0-9._/@+-]+$")
            ? "Enter a valid branch or tag name." : null;

    public static async Task<string> RunAsync(string directory, string operation, string value, CancellationToken cancellationToken)
    {
        string Ref()
        {
            if (ReferenceError(value) is { } error)
                throw new ArgumentException(error);
            return value;
        }

        string? continuation = null;
        if (operation is "Mark resolved" or "Finish merge" or "Abort merge")
        {
            var merge = await ReadMergeAsync(directory, cancellationToken)
                ?? throw new InvalidOperationException("No merge in progress. Refresh Status.");
            if (operation == "Mark resolved")
            {
                if (!merge.Conflicts.Contains(value, StringComparer.Ordinal))
                    throw new InvalidOperationException("This file is no longer conflicted. Refresh Status.");
                await RunAsync(merge.Root, "Check resolution", value, cancellationToken);
            }
            if (operation == "Finish merge" && merge.Conflicts.Length != 0)
                throw new InvalidOperationException("Resolve the remaining conflicts first.");
            if (operation != "Mark resolved")
            {
                if (merge.Operation == "Conflict" || value.Length > 0 && value != merge.Operation)
                    throw new InvalidOperationException("The operation changed. Refresh Status.");
                if (merge.Operation != "Merge")
                    continuation = merge.Operation.ToLowerInvariant();
            }
        }

        string[] arguments = operation switch
        {
            "Current branch" => ["branch", "--show-current"],
            "Commit hash" => ["rev-parse", "HEAD"],
            "Version" => ["describe", "--tags", "--always"],
            "Status" => ["status", "--short", "--branch"],
            "Branches" => ["branch", "--all", "--verbose"],
            "Local branches" => ["for-each-ref", "--format=%(refname:short)", "refs/heads/"],
            "Branch choices" => ["for-each-ref", "--format=%(HEAD)%(symref)%09%(refname)", "refs/heads/", "refs/remotes/"],
            "Recent commits" => ["log", "--graph", "--all", "-100", "--oneline", "--decorate", "--no-color"],
            "Stashes" => ["stash", "list", "--format=%gd  %cr  %s"],
            "Tags" => ["tag", "--list", "--sort=-version:refname"],
            "Fetch" => ["fetch", "--all", "--prune"],
            "Pull" => ["pull", "--ff-only"],
            "Push" => ["push"],
            "Switch branch" => ["switch", "--", Ref()],
            "Track remote branch" => ["switch", "--track", "--", Ref()],
            "Create branch" => ["switch", "-c", Ref()],
            "Delete merged branch" => ["branch", "-d", "--", Ref()],
            "Merge branch" => ["merge", "--no-edit", "--", Ref()],
            "Merge paths" => ["rev-parse", "--show-toplevel", "--git-path", "MERGE_HEAD", "--git-path", "CHERRY_PICK_HEAD",
                "--git-path", "REVERT_HEAD", "--git-path", "rebase-merge", "--git-path", "rebase-apply"],
            "Conflicts" => ["diff", "--name-only", "--diff-filter=U", "-z", "--no-relative"],
            "Check resolution" => ["diff", "--check", "--", $":(top,literal){value}"],
            "Mark resolved" => ["add", "--", $":(top,literal){value}"],
            "Finish merge" => ["commit", "--no-edit"],
            "Abort merge" => ["merge", "--abort"],
            "Create tag" => ["tag", "-a", "-m", Ref(), "--", Ref()],
            "Push tag" => ["push", "origin", $"refs/tags/{Ref()}"],
            _ => throw new ArgumentException("Unknown Git operation.")
        };
        if (continuation != null)
            arguments = ["-c", "core.editor=:", continuation, operation == "Finish merge" ? "--continue" : "--abort"];
        return await InvokeAsync(directory, arguments, cancellationToken,
            raw: operation is "Merge paths" or "Conflicts" or "Branch choices");
    }

    internal static async Task<string> InvokeAsync(string directory, string[] arguments,
        CancellationToken cancellationToken, bool raw = true, string? index = null, string? input = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException("Choose an existing repository directory.");

        var options = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = input is not null,
            StandardOutputEncoding = new System.Text.UTF8Encoding(false, raw),
            CreateNoWindow = true
        };
        foreach (var argument in new[] { "-c", "core.quotepath=false" }.Concat(arguments))
            options.ArgumentList.Add(argument);
        options.Environment["GIT_TERMINAL_PROMPT"] = "0";
        if (index is not null)
            options.Environment["GIT_INDEX_FILE"] = index;

        using var process = Process.Start(options) ?? throw new InvalidOperationException("Git could not start.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(120));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var errors = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            if (input is not null)
            {
                await process.StandardInput.BaseStream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(input), timeout.Token);
                process.StandardInput.Close();
            }
            await process.WaitForExitAsync(timeout.Token);
            var result = await output;
            var error = await errors;
            if (process.ExitCode != 0)
                throw new InvalidOperationException((result + error).Trim());
            if (raw)
                return result;
            return (result + error).TrimEnd();
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            throw;
        }
    }
}
