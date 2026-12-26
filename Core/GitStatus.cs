using System.Diagnostics;

namespace ProdKeeper.Core;

public static class GitStatus
{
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

        string[] arguments = operation switch
        {
            "Current branch" => ["branch", "--show-current"],
            "Commit hash" => ["rev-parse", "HEAD"],
            "Version" => ["describe", "--tags", "--always"],
            "Status" => ["status", "--short", "--branch"],
            "Branches" => ["branch", "--all", "--verbose"],
            "Local branches" => ["for-each-ref", "--format=%(refname:short)", "refs/heads/"],
            "Recent commits" => ["log", "-20", "--oneline", "--decorate"],
            "Tags" => ["tag", "--list", "--sort=-version:refname"],
            "Fetch" => ["fetch", "--all", "--prune"],
            "Pull" => ["pull", "--ff-only"],
            "Push" => ["push"],
            "Switch branch" => ["switch", "--", Ref()],
            "Track remote branch" => ["switch", "--track", "--", Ref()],
            "Create branch" => ["switch", "-c", Ref()],
            "Delete merged branch" => ["branch", "-d", "--", Ref()],
            "Merge branch" => ["merge", "--no-edit", "--", Ref()],
            "Abort merge" => ["merge", "--abort"],
            "Create tag" => ["tag", "-a", "-m", Ref(), "--", Ref()],
            "Push tag" => ["push", "origin", $"refs/tags/{Ref()}"],
            _ => throw new ArgumentException("Unknown Git operation.")
        };
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException("Choose an existing repository directory.");

        var options = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in new[] { "-c", "core.quotepath=false" }.Concat(arguments))
            options.ArgumentList.Add(argument);
        options.Environment["GIT_TERMINAL_PROMPT"] = "0";

        using var process = Process.Start(options) ?? throw new InvalidOperationException("Git could not start.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(120));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var errors = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            var result = await output;
            var error = await errors;
            if (process.ExitCode != 0)
                throw new InvalidOperationException(error.Trim());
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
