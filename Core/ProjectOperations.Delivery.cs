using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ProdKeeper.Core;

public sealed partial class ProjectOperations
{
    internal static string DeliveryMode(JsonObject settings, string kind)
    {
        var mode = Text(settings, "deliveryMode");
        if (mode.Length == 0 && Text(settings, "command").Length > 0)
            return "custom"; // Existing command-based configurations predate the selector.
        if (mode == "custom" || (kind == "publish" ? mode is "dotnet" or "npm" or "folder"
            : mode is "local" or "network" or "ftp" or "ftps" or "sftp"))
            return mode;
        throw new InvalidOperationException($"Select a {kind} method.");
    }

    private static ProcessStartInfo Tool(string file, string cwd, params string[] args)
    {
        var info = new ProcessStartInfo(file)
        {
            WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        return info;
    }

    private static async Task<int> PublishFilesAsync(string mode, string cwd, string staging, string destination,
        JsonObject settings, Action<string> output, CancellationToken token)
    {
        if (mode == "folder" && Text(settings, "cwd").Length == 0 || !Directory.Exists(cwd))
            throw new DirectoryNotFoundException("Choose a source folder or configure the project repository.");
        cwd = Path.GetFullPath(cwd);
        if (IsInside(destination, cwd))
            throw new InvalidOperationException("The destination cannot contain the source folder.");
        var source = cwd;
        if (mode == "dotnet")
        {
            var project = Text(settings, "projectFile");
            if (project.Length > 0)
            {
                project = Path.GetFullPath(project, cwd);
                if (!File.Exists(project) || !IsInside(cwd, project) ||
                    !Regex.IsMatch(project, @"\.(cs|fs|vb)proj$", RegexOptions.IgnoreCase))
                    throw new InvalidOperationException("Select a .NET project file inside the source folder.");
            }
            // MSBuild interpolates PublishDir into item expressions. Keep user paths out of them.
            var scratch = Directory.CreateTempSubdirectory("prodkeeper-dotnet-");
            try
            {
                var options = Tool("dotnet.exe", cwd, "publish", project.Length > 0 ? project : cwd,
                    "--configuration", "Release", "--output", scratch.FullName);
                output("Publishing .NET release…");
                var exit = await RunProcessAsync(options, [], output, token);
                if (exit != 0) return exit;
                await CopyOutputAsync(scratch.FullName, staging, output, token);
                return 0;
            }
            finally { scratch.Delete(recursive: true); }
        }
        if (mode == "npm")
        {
            var buildFolder = Text(settings, "buildFolder");
            if (buildFolder.Length == 0 || !File.Exists(Path.Combine(cwd, "package.json")))
                throw new InvalidOperationException("Choose a folder with package.json and specify the build output folder.");
            source = Path.GetFullPath(buildFolder, cwd);
            if (!IsInside(cwd, source) || IsInside(source, cwd))
                throw new InvalidOperationException("The build output must be a subfolder of the source folder.");
        }
        if (IsInside(source, destination) || IsInside(destination, source))
            throw new InvalidOperationException("Choose a destination outside the folder being copied.");
        if (mode == "npm")
        {
            output("Running npm build…");
            var result = await RunProcessAsync(Tool(Path.Combine(Environment.SystemDirectory, "cmd.exe"), cwd,
                "/d", "/c", "npm", "run", "build"), [], output, token);
            if (result != 0) return result;
        }
        await CopyOutputAsync(source, staging, output, token);
        return 0;
    }

    private static IEnumerable<(string Path, string Relative)> OutputFiles(string source)
    {
        if (File.Exists(source))
        {
            yield return (source, Path.GetFileName(source));
            yield break;
        }
        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException($"Output folder not found: {source}");
        foreach (var file in Directory.EnumerateFiles(source, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
        }))
            yield return (file, Path.GetRelativePath(source, file));
    }

    private static async Task CopyOutputAsync(string source, string destination, Action<string> output, CancellationToken token)
    {
        var count = 0;
        foreach (var (file, relative) in OutputFiles(source))
        {
            token.ThrowIfCancellationRequested();
            var target = Path.Combine(destination, relative);
            var directory = Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            for (var current = directory; current != null && IsInside(destination, current.FullName); current = current.Parent)
                if (current.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException($"Cannot copy through a linked directory: {current.FullName}");
            var temporary = target + "." + Guid.NewGuid().ToString("N") + ".partial";
            try
            {
                await using (var input = File.OpenRead(file))
                await using (var stream = File.Open(temporary, FileMode.CreateNew, FileAccess.Write))
                    await input.CopyToAsync(stream, token);
                token.ThrowIfCancellationRequested();
                File.Move(temporary, target, true);
                count++;
            }
            finally { File.Delete(temporary); }
        }
        if (count == 0) throw new IOException("The source folder contains no files.");
        output($"Copied {count} files.");
    }

    private sealed class TransferTarget
    {
        private string Mode { get; init; } = "";
        private string Destination { get; init; } = "";
        private string Host { get; init; } = "";
        private string User { get; init; } = "";
        private string Password { get; init; } = "";
        private int Port { get; init; }

        public string Description => Host.Length == 0 ? Destination :
            $"{Mode.ToUpperInvariant()} {User}@{Host}:{Port}{Destination}" +
            (Mode == "ftp" ? "\nFTP sends credentials and files without encryption." : "");

        internal static TransferTarget Create(string mode, JsonObject settings, JsonObject vault, string projectId)
        {
            if (mode is "local" or "network")
            {
                var target = Text(settings, "targetDir");
                if (!Path.IsPathFullyQualified(target) || (mode == "network" && !target.StartsWith(@"\\") && !target.StartsWith("//")))
                    throw new InvalidOperationException("Choose an absolute destination folder. Network paths must start with \\\\.");
                return new TransferTarget { Mode = mode, Destination = Path.GetFullPath(target) };
            }
            var host = Text(settings, "server");
            var user = Text(settings, "username");
            var path = Text(settings, "remoteDir");
            var port = Text(settings, "port");
            if (port.Length == 0) port = mode == "sftp" ? "22" : "21";
            if (Uri.CheckHostName(host) is not (UriHostNameType.Dns or UriHostNameType.IPv4) ||
                !Regex.IsMatch(host, @"\A[a-zA-Z0-9][a-zA-Z0-9.-]*\z"))
                throw new InvalidOperationException("Enter a server hostname or IPv4 address.");
            if (!int.TryParse(port, out var number) || number is < 1 or > 65535)
                throw new InvalidOperationException("Enter a port between 1 and 65535.");
            if (!Regex.IsMatch(user, @"\A[\w.][\w.@-]*\z") || mode == "sftp" && user.Contains('@'))
                throw new InvalidOperationException("Enter a valid server username.");
            if (!path.StartsWith('/') || path.Split('/').Contains("..") || path.IndexOfAny(['\r','\n','"','\\','\0']) >= 0)
                throw new InvalidOperationException("Use an absolute remote folder such as /releases.");
            var password = "";
            if (mode != "sftp")
            {
                var secretId = Text(settings, "passwordId");
                var entry = Entries(vault).FirstOrDefault(e => secretId.Length > 0 && Text(e,"id") == secretId &&
                    (Text(e,"projectId").Length == 0 || Text(e,"projectId") == projectId));
                password = entry == null ? "" : Text(entry, "secret");
                if (password.Length == 0 || password.IndexOfAny(['\r','\n','\0']) >= 0)
                    throw new InvalidOperationException("Choose a password from the vault.");
            }
            return new TransferTarget { Mode = mode, Destination = path, Host = host, User = user, Port = number, Password = password };
        }

        internal void ValidateSource(string? source)
        {
            if (source == null || !File.Exists(source) && !Directory.Exists(source))
                throw new IOException("The selected output is unavailable.");
            if (Host.Length == 0 && (Directory.Exists(source)
                ? IsInside(source, Destination) || IsInside(Destination, source)
                : Path.GetFullPath(source).Equals(Path.Combine(Destination, Path.GetFileName(source)), StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Choose a separate deployment destination.");
        }

        internal async Task<int> SendAsync(string source, Action<string> output, CancellationToken token)
        {
            if (Host.Length == 0)
            {
                await CopyOutputAsync(source, Destination, output, token);
                return 0;
            }
            var cwd = Directory.Exists(source) ? source : Path.GetDirectoryName(source)!;
            if (Mode == "sftp")
            {
                // Use the user's OpenSSH agent and known hosts without interactive prompts.
                var info = Tool(Path.Combine(Environment.SystemDirectory, "OpenSSH", "sftp.exe"), cwd,
                    "-b", "-", "-oBatchMode=yes", "-oStrictHostKeyChecking=yes", "-P", Port.ToString(), $"{User}@{Host}");
                var batch = new StringBuilder().AppendLine($"cd \"{Destination}\"");
                var dirs = new HashSet<string>();
                var count = 0;
                foreach (var (_, relative) in OutputFiles(source))
                {
                    var path = relative.Replace('\\','/');
                    if (path.IndexOfAny(['[',']','\r','\n','"']) >= 0)
                        throw new IOException($"Unsupported SFTP filename: {relative}");
                    var folder = ".";
                    foreach (var part in path.Split('/').SkipLast(1))
                    {
                        folder += "/" + part;
                        if (dirs.Add(folder)) batch.AppendLine($"-mkdir \"{folder}\"");
                    }
                    batch.AppendLine($"put \"./{path}\" \"./{path}\"");
                    count++;
                }
                if (count == 0) throw new IOException("The source folder contains no files.");
                return await RunProcessAsync(info, [], output, token, batch.ToString());
            }
            // Pass credentials through stdin, never on the command line.
            var auth = $"user = \"{User}:{Password.Replace("\\","\\\\").Replace("\"","\\\"")}\"\n";
            var uploaded = 0;
            foreach (var (file, relative) in OutputFiles(source))
            {
                var path = Destination.TrimEnd('/') + "/" + relative.Replace('\\','/');
                var url = $"ftp://{Host}:{Port}/" + string.Join("/", path.Split('/').Select(Uri.EscapeDataString));
                var info = Tool(Path.Combine(Environment.SystemDirectory, "curl.exe"), cwd,
                    "--disable", "--silent", "--show-error", "--fail", "--globoff", "--ftp-create-dirs",
                    "--config", "-", "--upload-file", file, "--url", url);
                if (Mode == "ftps") info.ArgumentList.Add("--ssl-reqd");
                var result = await RunProcessAsync(info, [Password], output, token, auth);
                if (result != 0) return result;
                uploaded++;
            }
            if (uploaded == 0) throw new IOException("The source folder contains no files.");
            output($"Uploaded {uploaded} files.");
            return 0;
        }
    }
}
