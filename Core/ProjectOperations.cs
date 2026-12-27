using System.Data.Common;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ProdKeeper.Core;

public sealed class ProjectOperations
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
        var environment = kind == "backup" && Text(settings, "type") != "command"
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            : ReadEnvironment(settings, vault, Text(project, "id"));
        if (kind == "dbupdate")
        {
            var backupId = Text(settings, "backupId");
            if (backupId.Length != 0)
            {
                var backup = (project["backups"] as JsonArray ?? []).OfType<JsonObject>()
                    .SingleOrDefault(item => Text(item, "id") == backupId) ??
                    throw new InvalidOperationException("The configured pre-update backup was not found.");
                var result = await RunAsync("backup", project, backup, vault, output, token);
                if (result.ExitCode != 0)
                    return result;
            }
        }
        if (kind is not ("backup" or "publish"))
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
        var versioned = kind == "backup" || settings["versioned"]?.GetValue<bool>() == true;
        var versionName = versioned ? $"{name}-{stamp}" : name;

        if (kind == "backup" && Text(settings, "type") == "database")
        {
            var database = Database(settings, vault, Text(project, "id"));
            Directory.CreateDirectory(destination);
            var file = Path.Combine(destination, versionName + ".bak");
            if (File.Exists(file))
                throw new IOException("The backup file already exists.");
            var result = await RunSqlAsync(database,
                $"BACKUP DATABASE {SqlIdentifier(database.Name)} TO DISK = {SqlString(file)} WITH NOINIT, CHECKSUM;",
                output, token);
            if (result != 0)
                return new(result);
            if (!File.Exists(file) || new FileInfo(file).Length == 0)
                throw new IOException("SQL Server reported success but the artifact is missing or empty. Use a destination visible to SQL Server and ProdKeeper.");
            Prune(destination, name, settings, file);
            return new(0, file);
        }

        if (kind == "backup" && Text(settings, "type") != "command")
        {
            var source = Text(settings, "source");
            if (!Directory.Exists(source))
                throw new DirectoryNotFoundException("Choose an existing backup source directory.");
            source = Path.GetFullPath(source);
            if (IsInside(source, destination))
                throw new InvalidOperationException("Choose a destination outside the source directory.");
            var exclusions = Text(settings, "exclude").Split([',', '،', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var file = Path.Combine(destination, versionName + ".zip");
            await ZipAsync(source, file, exclusions, overwrite: false, token);
            Prune(destination, name, settings, file);
            return new(0, file);
        }

        Directory.CreateDirectory(destination);
        if (kind == "backup")
        {
            environment["BACKUP_DIR"] = destination;
            environment["BACKUP_STAMP"] = stamp;
            environment["BACKUP_PREFIX"] = name;
            var result = await RunCommandAsync(command, shell, cwd, environment, output, token);
            if (result != 0)
                return new(result);
            var artifact = Directory.EnumerateFiles(destination, versionName + ".*").FirstOrDefault();
            if (artifact is null)
                throw new IOException("The backup command did not create an artifact with the expected name.");
            Prune(destination, name, settings, artifact);
            return new(0, artifact);
        }

        var zip = settings["zip"]?.GetValue<bool>() == true;
        var staging = zip ? Directory.CreateTempSubdirectory("prodkeeper-publish-").FullName
            : versioned ? Path.Combine(destination, versionName) : destination;
        try
        {
            if (cwd.Length != 0 && Path.GetRelativePath(Path.GetFullPath(cwd), staging) == ".")
                throw new InvalidOperationException("The publish directory must differ from the working directory.");
            Directory.CreateDirectory(staging);
            environment["PUBLISH_DIR"] = staging;
            command = ExpandPublishOutput(command, shell);
            environment["PUBLISH_STAMP"] = stamp;
            environment["PUBLISH_NAME"] = name;
            var result = await RunCommandAsync(command, shell, cwd, environment, output, token);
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

    public static async Task<JobResult> DeployAsync(JsonObject project, JsonObject settings, JsonObject vault,
        Action<string> output, Func<string, string, bool, Task<bool>> approve, CancellationToken token)
    {
        if (Flag(settings, "auto") || Flag(settings, "autoRollback"))
            throw new InvalidOperationException("This configuration requires automatic rollout or automatic rollback, which ProdKeeper does not yet support.");

        var id = Text(project, "id");
        var directory = Text(project, "repoPath");
        var branch = Text(settings, "branch");
        var strategy = Text(settings, "strategy");
        if (strategy.Length == 0)
            strategy = "direct";
        if (strategy == "bluegreen")
            throw new InvalidOperationException("ProdKeeper does not yet support blue-green slot switching.");
        if (strategy is not ("direct" or "rolling" or "canary"))
            throw new InvalidOperationException("Unrecognized release strategy.");

        var configuredEnvironment = Text(settings, "envId");
        var endpoint = Find("envs", configuredEnvironment);
        var backup = Find("backups", Text(settings, "backupId"));
        var publish = Find("ops", Text(settings, "publishId"), "publish");
        var existing = Text(settings, "artifactPath");
        if (existing.Length > 0 && publish != null)
            throw new InvalidOperationException("Choose an existing output or a publish configuration, not both.");
        if (existing.Length > 0 && !File.Exists(existing) && !Directory.Exists(existing))
            throw new InvalidOperationException($"Published output is no longer available: {existing}");
        var update = Find("ops", Text(settings, "dbUpdateId"), "db");
        var test = Flag(settings, "preTest") ? project["test"] as JsonObject : null;
        if (Flag(settings, "preTest") && (test is null || Text(test, "command").Length == 0))
            throw new InvalidOperationException("This deployment requires a test command.");
        if (Text(settings, "command").Length == 0)
            throw new InvalidOperationException("Configure a deployment command.");
        if (directory.Length == 0 && branch.Length != 0)
            throw new InvalidOperationException("Configure a repository to check the deployment branch.");

        var percentages = Text(settings, "canarySteps", "10,50,100").Split([',', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Select(value => int.TryParse(value, out var number) ? number : 0)
            .Where(value => value is >= 1 and <= 100).Append(100).Distinct().Order().ToArray();
        var batches = strategy == "rolling" ? Number(settings, "batches", 3, 2, 10) : strategy == "canary" ? percentages.Length : 1;
        if (strategy != "direct" && (endpoint is null || Flag(settings, "noHealth")))
            throw new InvalidOperationException("Staged deployment requires an enabled health-check endpoint.");

        var environment = ReadEnvironment(settings, vault, id);
        environment["DEPLOY_NAME"] = Text(settings, "name");
        environment["DEPLOY_STRATEGY"] = strategy;
        if (endpoint is not null)
        {
            environment["DEPLOY_ENV"] = Text(endpoint, "name");
            environment["DEPLOY_URL"] = Text(endpoint, "url");
        }
        if (directory.Length != 0)
        {
            var current = await GitStatus.RunAsync(directory, "Current branch", "", token);
            if (branch.Length != 0 && current != branch)
                throw new InvalidOperationException($"Switch to {branch} before deploying.");
            var status = await GitStatus.ReadAsync(directory, token);
            if (status.Contains('\n') || status.Contains("ahead ", StringComparison.Ordinal))
                throw new InvalidOperationException("Commit your working changes and push the branch before deploying.");
            environment["DEPLOY_BRANCH"] = current;
            environment["DEPLOY_COMMIT"] = await GitStatus.RunAsync(directory, "Commit hash", "", token);
            environment["DEPLOY_VERSION"] = await GitStatus.RunAsync(directory, "Version", "", token);
        }

        var gate = Text(settings, "ciGate");
        if (gate == "block" && (project["ci"] is not JsonObject configuredCi || Text(configuredCi, "repo").Length == 0))
            throw new InvalidOperationException("Set up the GitHub repository before requiring CI.");
        if (project["ci"] is JsonObject ci && Text(ci, "repo").Length != 0 && gate != "off")
        {
            var tokenId = Text(ci, "tokenId");
            var secret = tokenId.Length == 0 ? "" : Entries(vault)
                .Where(entry => Text(entry, "id") == tokenId &&
                    (Text(entry, "projectId").Length == 0 || Text(entry, "projectId") == id))
                .Select(entry => Text(entry, "secret")).FirstOrDefault();
            if (secret is null || tokenId.Length != 0 && secret.Length == 0)
                throw new InvalidOperationException("The selected GitHub token is unavailable.");
            var github = new GitHubRepository(Text(ci, "repo"), secret);
            var requestedBranch = environment.GetValueOrDefault("DEPLOY_BRANCH", branch);
            var runs = await github.RunsAsync(requestedBranch, token);
            var head = environment.GetValueOrDefault("DEPLOY_COMMIT", "");
            var latest = (runs?["workflow_runs"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(run => head.Length == 0 || Text(run, "head_sha") == head)
                .GroupBy(run => Text(run, "workflow_id", Text(run, "name")))
                .Select(group => group.OrderByDescending(run => Text(run, "updated_at"), StringComparer.Ordinal).First()).ToArray();
            var green = latest.Length > 0 && latest.All(run =>
                Text(run, "status") == "completed" &&
                Text(run, "conclusion") is "success" or "neutral" or "skipped");
            if (!green && gate == "block")
                throw new InvalidOperationException("The required GitHub Actions checks have not passed for this commit.");
            if (!green)
                output("GitHub Actions has no passing result for all checks on this commit.");
        }
        async Task<JobResult> RunStep(string kind, JsonObject item)
        {
            output($"Starting {kind}.");
            return await RunAsync(kind, project, item, vault, output, token);
        }

        var steps = new List<(string Kind, JsonObject Spec)>();
        if (test is not null)
            steps.Add(("test", test));
        if (backup is not null)
            steps.Add(("backup", backup));
        if (publish is not null)
            steps.Add(("publish", publish));
        var results = new List<JobResult>();
        if (Flag(settings, "parallel"))
            results.AddRange(await Task.WhenAll(steps.Select(step => RunStep(step.Kind, step.Spec))));
        else
            foreach (var step in steps)
            {
                var result = await RunStep(step.Kind, step.Spec);
                if (result.ExitCode != 0)
                    return result;
                results.Add(result);
            }
        var failed = results.FirstOrDefault(result => result.ExitCode != 0);
        if (failed is not null)
            return failed;
        var artifact = publish is not null ? results[^1].Artifact : existing.Length > 0 ? existing : null;
        if (artifact is not null)
            environment["PUBLISH_OUT"] = artifact;

        var cwd = Text(settings, "cwd");
        if (cwd.Length == 0)
            cwd = directory;
        var shell = Text(settings, "shell", "cmd");
        var plan = Text(settings, "planCommand");
        var planOutput = new StringBuilder();
        if (plan.Length != 0)
        {
            var exitCode = await RunCommandAsync(plan, shell, cwd, environment, line =>
            {
                lock (planOutput)
                {
                    planOutput.AppendLine(line);
                    if (planOutput.Length > 3000)
                        planOutput.Remove(0, planOutput.Length - 3000);
                }
                output(line);
            }, token);
            if (exitCode != 0)
                return new(exitCode, artifact);
        }

        token.ThrowIfCancellationRequested();
        var target = endpoint is null ? Text(settings, "name") : Text(endpoint, "name", Text(endpoint, "url"));
        var input = artifact is null ? "" : $"\nOutput: {artifact}";
        if (!await approve(target, $"Deploy to {target}?{input}\n{planOutput}", Text(settings, "approval") == "type"))
            throw new OperationCanceledException("Deployment approval was declined.");
        token.ThrowIfCancellationRequested();

        if (update is not null)
        {
            if (backup is not null)
            {
                update = update.DeepClone().AsObject();
                update["backupId"] = "";
            }
            var result = await RunStep("dbupdate", update);
            if (result.ExitCode != 0)
                return result;
        }

        for (var index = 0; index < batches; index++)
        {
            if (strategy == "rolling")
            {
                environment["DEPLOY_BATCH"] = (index + 1).ToString();
                environment["DEPLOY_BATCHES"] = batches.ToString();
            }
            if (strategy == "canary")
            {
                environment["CANARY_PERCENT"] = percentages[index].ToString();
                environment["DEPLOY_STEP"] = (index + 1).ToString();
            }
            var result = await RunCommandAsync(Text(settings, "command"), shell, cwd, environment, output, token);
            if (result != 0)
                return new(result, artifact);
            if (endpoint is not null && !Flag(settings, "noHealth"))
            {
                await Task.Delay(TimeSpan.FromSeconds(2), token);
                var health = await CheckAsync(endpoint, vault, id, token);
                output(health.ToString());
                if (!health.IsHealthy)
                    return new(1, artifact);
            }
            if (strategy == "canary" && index + 1 < batches)
                await Task.Delay(TimeSpan.FromSeconds(Number(settings, "canaryWait", 30, 0, 600)), token);
        }
        return new(0, artifact);

        JsonObject? Find(string group, string reference, string? type = null)
        {
            if (reference.Length == 0)
                return null;
            return (project[group] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(item =>
                Text(item, "id") == reference && (type is null || Text(item, "type") == type)) ??
                throw new InvalidOperationException($"A deployment configuration references a missing {group} entry.");
        }
    }

    private static bool Flag(JsonObject item, string field) => item[field]?.GetValue<bool>() == true;

    private static int Number(JsonObject item, string field, int fallback, int minimum, int maximum) =>
        int.TryParse(Text(item, field), out var number) ? Math.Clamp(number, minimum, maximum) : fallback;

    // Let the shell expand the path as data so special characters cannot become commands.
    private static string ExpandPublishOutput(string command, string shell)
    {
        var powershell = shell == "powershell";
        var reference = powershell ? "${env:PUBLISH_DIR}" : "%PUBLISH_DIR%";
        var pattern = powershell ? @"""\{output\}""|'\{output\}'|\{output\}" : @"""\{output\}""|\{output\}";
        return Regex.Replace(command, pattern, _ => $"\"{reference}\"");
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
        Action<string> output, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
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

        try
        {
            await Task.WhenAll(process.WaitForExitAsync(token), DrainAsync(process.StandardOutput), DrainAsync(process.StandardError));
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

        var database = Text(settings, "dbId");
        if (database.Length != 0)
        {
            var entry = DatabaseEntry(settings, vault, projectId);
            var name = DatabaseVariable(settings, entry);
            if (!environment.TryAdd(name, Text(entry, "secret")))
                throw new InvalidOperationException("The database variable is already defined in Environment variables.");
        }
        return environment;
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
