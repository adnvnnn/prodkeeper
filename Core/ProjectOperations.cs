using System.Data.Common;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ProdKeeper.Core;

public sealed partial class ProjectOperations
{
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    });

    public static async Task<HealthResult> CheckAsync(JsonObject endpoint, JsonObject vault, string projectId, CancellationToken token)
    {
        var url = Text(endpoint, "checkUrl");
        if (url.Length == 0)
            url = Text(endpoint, "url");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) ||
            address.Scheme is not ("http" or "https") || address.UserInfo.Length != 0)
            throw new InvalidOperationException("Enter an HTTP or HTTPS URL without embedded credentials.");

        var method = Text(endpoint, "method").ToUpperInvariant();
        if (method.Length == 0)
            method = "GET";
        if (method is not ("GET" or "HEAD" or "POST" or "PUT" or "PATCH" or "DELETE" or "OPTIONS"))
            throw new InvalidOperationException("Unsupported HTTP method.");

        using var request = new HttpRequestMessage(new HttpMethod(method), address);
        request.Headers.UserAgent.ParseAdd("ProdKeeper/1.0");
        foreach (var line in Lines(Text(endpoint, "headers")))
        {
            var separator = line.IndexOf(':');
            if (separator <= 0)
                throw new InvalidOperationException("Use Name: value for each header.");
            var name = line[..separator].Trim();
            var value = Regex.Replace(line[(separator + 1)..].Trim(), @"@([\w.-]+)", match =>
                FindSecret(vault, projectId, match.Groups[1].Value) ?? match.Value);
            request.Headers.Add(name, value);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var clock = Stopwatch.StartNew();
        var expected = Text(endpoint, "expect");
        using var response = await SendCheckAsync(request, expected, timeout.Token);
        var status = (int)response.StatusCode;
        var ok = expected.Length == 0 ? response.IsSuccessStatusCode : int.TryParse(expected, out var code) && status == code;
        var keyword = Text(endpoint, "keyword");
        if (keyword.Length != 0)
        {
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            var buffer = new byte[65536];
            var count = await stream.ReadAtLeastAsync(buffer, buffer.Length, false, timeout.Token);
            ok &= Encoding.UTF8.GetString(buffer, 0, count).Contains(keyword, StringComparison.Ordinal);
        }
        return new(ok, status, clock.ElapsedMilliseconds);
    }

    private static async Task<HttpResponseMessage> SendCheckAsync(HttpRequestMessage request, string expected, CancellationToken token)
    {
        var address = request.RequestUri!;
        var includeHeaders = true;
        for (var hop = 0; ; hop++)
        {
            using var current = new HttpRequestMessage(request.Method, address);
            if (includeHeaders)
                foreach (var header in request.Headers)
                    current.Headers.TryAddWithoutValidation(header.Key, header.Value);

            var response = await Http.SendAsync(current, HttpCompletionOption.ResponseHeadersRead, token);
            var status = (int)response.StatusCode;
            if (status is not (301 or 302 or 303 or 307 or 308) ||
                request.Method.Method is not ("GET" or "HEAD") ||
                (int.TryParse(expected, out var code) && code == status) ||
                response.Headers.Location is not Uri location)
                return response;

            response.Dispose();
            if (hop >= 5)
                throw new HttpRequestException("Health check exceeded five redirects.");
            var next = new Uri(address, location);
            if (next.Scheme is not ("http" or "https") || next.UserInfo.Length != 0 ||
                (address.Scheme == "https" && next.Scheme == "http"))
                throw new HttpRequestException("Unsafe health check redirect.");
            includeHeaders &= address.Scheme == next.Scheme && address.Authority == next.Authority;
            address = next;
        }
    }

    public static async Task<JobResult> RunAsync(string kind, JsonObject project, JsonObject settings, JsonObject vault,
        Action<string> output, CancellationToken token)
    {
        var cwd = Text(settings, "cwd");
        if (cwd.Length == 0)
            cwd = Text(project, "repoPath");
        var command = Text(settings, "command");
        var shell = Text(settings, "shell", "cmd");
        if (kind == "database-test")
            return new(await RunSqlAsync(Database(settings, vault, Text(project, "id")),
                "SET NOCOUNT ON; SELECT @@VERSION;", output, token, useTargetDatabase: true));
        if (kind == "database-restore")
        {
            var database = Database(settings, vault, Text(project, "id"));
            var file = Text(settings, "restoreFile");
            if (!Path.IsPathFullyQualified(file) || !Path.GetExtension(file).Equals(".bak", StringComparison.OrdinalIgnoreCase) || !File.Exists(file))
                throw new IOException("Enter the full path of a .bak file visible to ProdKeeper and SQL Server.");
            if (database.Name.Equals("master", StringComparison.OrdinalIgnoreCase) ||
                database.Name.Equals("tempdb", StringComparison.OrdinalIgnoreCase) ||
                database.Name.Equals("model", StringComparison.OrdinalIgnoreCase) ||
                database.Name.Equals("msdb", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("System databases cannot be restored from ProdKeeper.");

            var databaseName = SqlIdentifier(database.Name);
            var literal = SqlString(database.Name);
            var path = SqlString(Path.GetFullPath(file));
            var sql = $"""
                DECLARE @changedMode bit = 0;
                BEGIN TRY
                    RESTORE VERIFYONLY FROM DISK = {path};
                    IF DB_ID({literal}) IS NOT NULL
                    BEGIN
                        ALTER DATABASE {databaseName} SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                        SET @changedMode = 1;
                    END;
                    RESTORE DATABASE {databaseName} FROM DISK = {path} WITH REPLACE, RECOVERY;
                    ALTER DATABASE {databaseName} SET MULTI_USER;
                END TRY
                BEGIN CATCH
                    IF @changedMode = 1 AND DB_ID({literal}) IS NOT NULL
                        ALTER DATABASE {databaseName} SET MULTI_USER;
                    THROW;
                END CATCH;
                """;
            return new(await RunSqlAsync(database, sql, output, token));
        }
        var environment = kind == "publish"
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            : ReadEnvironment(settings, vault, Text(project, "id"));
        if (kind is not "publish")
            return new(await RunCommandAsync(command, shell, cwd, environment, output, token));

        var destination = Text(settings, "destDir");
        if (destination.Length == 0)
            throw new InvalidOperationException("A destination directory is required.");
        destination = Path.GetFullPath(destination);
        var name = Regex.Replace(Text(settings, "name", kind), @"[^\p{L}\p{N}._-]+", "_");
        name = name.Trim('.', '-');
        if (name.Length == 0)
            name = kind;
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmssfff");
        var versioned = settings["versioned"]?.GetValue<bool>() == true;
        var versionName = versioned ? $"{name}-{stamp}" : name;

        Directory.CreateDirectory(destination);

        var zip = settings["zip"]?.GetValue<bool>() == true;
        var staging = zip ? Directory.CreateTempSubdirectory("prodkeeper-publish-").FullName
            : versioned ? Path.Combine(destination, versionName) : destination;
        try
        {
            if (cwd.Length != 0 && Path.GetRelativePath(Path.GetFullPath(cwd), staging) == ".")
                throw new InvalidOperationException("The publish directory must differ from the working directory.");
            Directory.CreateDirectory(staging);
            var mode = DeliveryMode(settings, "publish");
            var result = mode == "custom"
                ? await RunCommandAsync(ExpandArguments(command, shell, new() { ["output"] = staging, ["stamp"] = stamp, ["name"] = name }),
                    shell, cwd, environment, output, token)
                : await PublishFilesAsync(mode, cwd, staging, destination, settings, output, token);
            if (result != 0)
                return new(result);
            if (!Files(staging).Any())
                throw new IOException("The publish directory is empty. Write the command output to \"{output}\".");
            var artifact = zip ? Path.Combine(destination, versionName + ".zip") : staging;
            if (zip)
                await ZipAsync(staging, artifact, [], overwrite: !versioned, token);
            if (versioned)
                Prune(destination, name, settings, artifact);
            return new(0, artifact);
        }
        finally
        {
            if (zip)
                Directory.Delete(staging, recursive: true);
        }
    }

    private static bool Flag(JsonObject item, string field) => item[field]?.GetValue<bool>() == true;

    private static int Number(JsonObject item, string field, int fallback, int minimum, int maximum) =>
        int.TryParse(Text(item, field), out var number) ? Math.Clamp(number, minimum, maximum) : fallback;

    private static string ExpandArguments(string command, string shell, Dictionary<string, string> values)
    {
        // Replace complete arguments once. Never reinterpret placeholders inside a value.
        if (Regex.IsMatch(command, @"(?i)(?:%|\$\{?env:)PUBLISH_(?:DIR|OUT)\b"))
            throw new InvalidOperationException("Replace the old publish path variable with \"{output}\".");
        const string pattern = """(["']?)\{(output|stamp|name|strategy|environment|url|branch|commit|version|batch|batches|percent|step)\}\1""";
        var scanned = 0;
        return Regex.Replace(command, pattern, match =>
        {
            var key = match.Groups[2].Value;
            var end = match.Index + match.Length;
            // Nested command strings require a second layer of shell-specific escaping.
            var quote = '\0';
            for (var i = scanned; i < match.Index; i++)
            {
                var c = command[i];
                if (c == quote) quote = '\0';
                else if (quote == '\0' && (c == '"' || shell == "powershell" && c == '\''))
                    quote = c;
            }
            scanned = end;
            if (quote != '\0' || (match.Index > 0 && !char.IsWhiteSpace(command[match.Index - 1])) ||
                (end < command.Length && !char.IsWhiteSpace(command[end])))
                throw new InvalidOperationException($"Use {{{key}}} as a separate command argument.");
            if (!values.TryGetValue(key, out var value) || value.Length == 0)
                throw new InvalidOperationException($"No value is available for {{{key}}}.");
            if (value.IndexOfAny(['\r', '\n', '\0']) >= 0)
                throw new InvalidOperationException($"Invalid value for {{{key}}}.");
            if (shell == "powershell")
                return "'" + Regex.Replace(value, "['\u2018\u2019\u201a\u201b]", "'$0") + "'";
            if (value.Contains('"') || value.Contains('%'))
                throw new InvalidOperationException($"Use PowerShell for {{{key}}} values containing quotes or percent signs.");
            return $"\"{value}\"";
        });
    }

    private static async Task<int> RunCommandAsync(string command, string shell, string cwd,
        Dictionary<string, string> environment, Action<string> output, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(command))
            throw new InvalidOperationException("Configure a command first.");
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Configured project commands require Windows.");
        if (cwd.Length != 0 && !Directory.Exists(cwd))
            throw new DirectoryNotFoundException("The working directory does not exist.");

        var powershell = shell == "powershell";
        var options = new ProcessStartInfo(powershell ? "powershell.exe" : "cmd.exe")
        {
            WorkingDirectory = cwd,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        if (powershell)
        {
            foreach (var flag in new[] { "-NoProfile", "-NonInteractive", "-Command", command })
                options.ArgumentList.Add(flag);
        }
        else
            options.Arguments = "/d /s /c \"" + command + "\"";
        foreach (var pair in environment)
            options.Environment[pair.Key] = pair.Value;

        return await RunProcessAsync(options, CommandSecrets(environment.Values), output, token);
    }

    private static IEnumerable<string> CommandSecrets(IEnumerable<string> values)
    {
        foreach (var value in values)
        {
            yield return value;
            if (value.Contains("://", StringComparison.Ordinal) && Uri.TryCreate(value, UriKind.Absolute, out var uri)
                && uri.UserInfo.IndexOf(':') is >= 0 and var separator)
            {
                var passwordPart = uri.UserInfo[(separator + 1)..];
                yield return passwordPart;
                yield return Uri.UnescapeDataString(passwordPart);
            }
            // Tools sometimes print just the password from a connection string.
            if (!value.Contains('='))
                continue;
            var connection = new DbConnectionStringBuilder();
            try { connection.ConnectionString = value; }
            catch (ArgumentException) { continue; } // Ordinary environment value.
            foreach (var key in new[] { "Password", "Pwd" })
                if (connection.TryGetValue(key, out var password) && password is string { Length: > 0 } secret)
                    yield return secret;
        }
    }

    private static async Task<int> RunProcessAsync(ProcessStartInfo options, IEnumerable<string> secrets,
        Action<string> output, CancellationToken token, string? standardInput = null)
    {
        token.ThrowIfCancellationRequested();
        if (standardInput != null)
        {
            options.RedirectStandardInput = true;
            options.StandardInputEncoding = new UTF8Encoding(false);
        }
        var redactions = secrets.SelectMany(value => value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)).Distinct()
            .OrderByDescending(value => value.Length).ToArray();
        using var process = Process.Start(options) ?? throw new InvalidOperationException("Could not start the command.");
        async Task DrainAsync(StreamReader stream)
        {
            while (await stream.ReadLineAsync(token) is { } line)
            {
                foreach (var secret in redactions)
                    line = line.Replace(secret, "••••••", StringComparison.Ordinal);
                output(line);
            }
        }

        async Task WriteInputAsync()
        {
            if (standardInput == null) return;
            using var writer = process.StandardInput;
            await writer.WriteAsync(standardInput.AsMemory(), token);
        }
        try
        {
            await Task.WhenAll(process.WaitForExitAsync(token), DrainAsync(process.StandardOutput), DrainAsync(process.StandardError), WriteInputAsync());
            return process.ExitCode;
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
    }

    public static string DatabaseTarget(JsonObject settings, JsonObject vault, string projectId)
    {
        var database = Database(settings, vault, projectId);
        return $"{database.Server}/{database.Name}";
    }

    private static SqlDatabase Database(JsonObject settings, JsonObject vault, string projectId)
    {
        var entry = DatabaseEntry(settings, vault, projectId);
        var connection = new DbConnectionStringBuilder { ConnectionString = Text(entry, "secret") };
        string Value(params string[] keys)
        {
            foreach (var key in keys)
                if (connection.TryGetValue(key, out var value))
                    return Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "";
            return "";
        }

        var server = Value("server", "data source", "address", "addr", "network address");
        var name = Value("database", "initial catalog");
        var integrated = Enabled(Value("integrated security", "trusted_connection"));
        var user = integrated ? "" : Value("user id", "uid", "user");
        if (server.Length == 0 || name.Length == 0 || (!integrated && user.Length == 0))
            throw new InvalidOperationException("The SQL Server connection string requires a server, database, and authentication.");
        return new(server, name, user, Value("password", "pwd"), Enabled(Value("trustservercertificate")));
    }

    private static bool Enabled(string value) => value.ToLowerInvariant() is "true" or "yes" or "sspi";
    private static string SqlIdentifier(string value) => "[" + value.Replace("]", "]]") + "]";
    private static string SqlString(string value) => "N'" + value.Replace("'", "''") + "'";

    private static Task<int> RunSqlAsync(SqlDatabase database, string sql, Action<string> output, CancellationToken token, bool useTargetDatabase = false)
    {
        var options = new ProcessStartInfo("sqlcmd")
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true
        };
        var arguments = new List<string> { "-S", database.Server, "-b", "-l", "10", "-x" };
        if (database.User.Length == 0)
            arguments.Add("-E");
        else
        {
            arguments.AddRange(["-U", database.User]);
            options.Environment["SQLCMDPASSWORD"] = database.Password;
        }
        if (database.TrustCertificate)
            arguments.Add("-C");
        arguments.AddRange(["-d", useTargetDatabase ? database.Name : "master", "-Q", sql]);
        foreach (var argument in arguments)
            options.ArgumentList.Add(argument);
        return RunProcessAsync(options, [database.Password], output, token);
    }

    internal static JsonObject DatabaseEntry(JsonObject settings, JsonObject vault, string projectId)
    {
        var id = Text(settings, "dbId");
        var entry = Entries(vault).FirstOrDefault(item =>
            Text(item, "id") == id && Text(item, "kind") == "db" &&
            (Text(item, "projectId").Length == 0 || Text(item, "projectId") == projectId));
        return entry is not null && Text(entry, "secret").Length != 0 ? entry
            : throw new InvalidOperationException("The configured database secret was not found.");
    }

    private sealed record SqlDatabase(string Server, string Name, string User, string Password, bool TrustCertificate);

    private static Dictionary<string, string> ReadEnvironment(JsonObject settings, JsonObject vault, string projectId)
    {
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in Lines(Text(settings, "envSpec")))
        {
            var separator = line.IndexOf('=');
            if (separator <= 0 || !Regex.IsMatch(line[..separator].Trim(), @"^[A-Za-z_][A-Za-z0-9_]*$"))
                throw new InvalidOperationException("Use NAME=value for each environment variable.");
            var value = line[(separator + 1)..].Trim();
            environment[line[..separator].Trim()] = value.StartsWith('@')
                ? FindSecret(vault, projectId, value[1..].Trim()) ?? throw new InvalidOperationException("A referenced vault entry has no secret.")
                : value;
        }

        AddDatabaseEnvironment(environment, settings, vault, projectId);
        return environment;
    }

    private static void AddDatabaseEnvironment(Dictionary<string, string> environment, JsonObject settings, JsonObject vault, string projectId)
    {
        var database = Text(settings, "dbId");
        if (database.Length != 0)
        {
            var entry = DatabaseEntry(settings, vault, projectId);
            var name = DatabaseVariable(settings, entry);
            if (!environment.TryAdd(name, Text(entry, "secret")))
                throw new InvalidOperationException("The database variable is already defined in Environment variables.");
        }
    }

    // Older operations inherit the previous name until saved with an explicit mapping.
    internal static string LegacyDatabaseVariable(JsonObject settings, JsonObject entry)
    {
        var legacy = Text(entry, "envName");
        return legacy.Length == 0 && !settings.ContainsKey("dbVariable") ? "ConnectionStrings__Default" : legacy;
    }

    internal static string DatabaseVariable(JsonObject settings, JsonObject entry)
    {
        var name = Text(settings, "dbVariable");
        if (name.Length == 0)
            name = LegacyDatabaseVariable(settings, entry);
        ValidateDatabaseVariable(name);
        return name;
    }

    internal static void ValidateDatabaseVariable(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException("Enter the database environment variable your command reads.");
        if (!Regex.IsMatch(name, @"\A[A-Za-z_][A-Za-z0-9_]*\z"))
            throw new InvalidOperationException("Use letters, digits and underscores for the variable name. Do not start with a digit.");
    }

    private static string? FindSecret(JsonObject vault, string projectId, string label) =>
        Entries(vault).Where(item => Text(item, "label").Equals(label, StringComparison.OrdinalIgnoreCase))
            .Where(item => Text(item, "projectId").Length == 0 || Text(item, "projectId") == projectId)
            .OrderByDescending(item => Text(item, "projectId") == projectId)
            .Select(item => Text(item, "secret")).FirstOrDefault(value => value.Length != 0);

    private static IEnumerable<JsonObject> Entries(JsonObject vault) =>
        vault["entries"] is JsonArray entries ? entries.OfType<JsonObject>() : [];

    private static IEnumerable<string> Lines(string text) => text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Where(line => !line.StartsWith('#'));

    private static bool IsInside(string parent, string child)
    {
        var relative = Path.GetRelativePath(parent, child);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static IEnumerable<string> Files(string source) => Directory.EnumerateFiles(source, "*", new EnumerationOptions
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint
    });

    private static async Task ZipAsync(string source, string destination, string[] exclusions, bool overwrite, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            await using (var stream = File.Open(temporary, FileMode.CreateNew))
            await using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                foreach (var file in Files(source))
                {
                    token.ThrowIfCancellationRequested();
                    var relative = Path.GetRelativePath(source, file).Replace('\\', '/');
                    if (exclusions.Any(pattern =>
                        System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern, relative) ||
                        relative.Split('/').Any(part => System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pattern, part))))
                        continue;
                    await using var entry = archive.CreateEntry(relative).Open();
                    await using var input = File.OpenRead(file);
                    await input.CopyToAsync(entry, token);
                }
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite);
        }
        finally { File.Delete(temporary); }
    }

    private static void Prune(string directory, string name, JsonObject settings, string current)
    {
        if (!int.TryParse(Text(settings, "keep"), out var keep) || keep <= 0)
            return;
        var pattern = new Regex("^" + Regex.Escape(name) + @"-\d{8}-\d{6}(?:\d{3})?(?:\..+)?$");
        var old = new DirectoryInfo(directory).EnumerateFileSystemInfos()
            .Where(item => !item.FullName.Equals(current, StringComparison.OrdinalIgnoreCase) && pattern.IsMatch(item.Name))
            .OrderByDescending(item => item.LastWriteTimeUtc)
            .Skip(keep - 1);
        foreach (var item in old)
        {
            if (item is DirectoryInfo folder && !item.Attributes.HasFlag(FileAttributes.ReparsePoint))
                folder.Delete(recursive: true);
            else
                item.Delete();
        }
    }

    public static string Text(JsonObject item, string field, string fallback = "") =>
        item[field] is JsonValue value ? value.ToString() : fallback;
}

public sealed record JobResult(int ExitCode, string? Artifact = null);

public sealed record HealthResult(bool IsHealthy, int StatusCode, long ElapsedMilliseconds)
{
    public override string ToString() =>
        $"{(IsHealthy ? "Healthy" : "Check failed")} · HTTP {StatusCode} · {ElapsedMilliseconds} ms";
}
