using System.Diagnostics;

namespace ProdKeeper.Core;

public static class GitStatus
{
    public static async Task<string> ReadAsync(string directory, CancellationToken cancellationToken)
    {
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
        foreach (var argument in new[] { "-c", "core.quotepath=false", "status", "--short", "--branch" })
            options.ArgumentList.Add(argument);
        options.Environment["GIT_TERMINAL_PROMPT"] = "0";

        using var process = Process.Start(options) ?? throw new InvalidOperationException("Git could not start.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var errors = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            var result = await output;
            var error = await errors;
            if (process.ExitCode != 0)
                throw new InvalidOperationException(error.Trim());
            return result.TrimEnd();
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            throw;
        }
    }
}
