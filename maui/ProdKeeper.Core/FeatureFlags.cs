using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ProdKeeper.Core;

public static class FeatureFlags
{
    private static readonly JsonSerializerOptions Formatting = new() { WriteIndented = true };

    public static IEnumerable<JsonObject> Environments(JsonObject project)
    {
        if (project["envs"] is JsonArray environments && environments.Count > 0)
            return environments.OfType<JsonObject>();
        return [new JsonObject { ["id"] = "default", ["name"] = "default" }];
    }

    public static JsonObject Document(JsonObject project, string environment)
    {
        var document = new JsonObject();
        foreach (var flag in (project["flags"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var key = ProjectOperations.Text(flag, "key");
            if (key.Length == 0)
                continue;
            var state = flag["env"]?[environment];
            var value = new JsonObject { ["enabled"] = (bool?)state?["on"] ?? false };
            switch (ProjectOperations.Text(flag, "kind"))
            {
                case "rollout":
                    value["rollout"] = Math.Clamp((int?)state?["pct"] ?? 100, 0, 100);
                    break;
                case "ab":
                    value["variants"] = Variants(ProjectOperations.Text(flag, "variants"));
                    break;
            }
            document.Add(key, value);
        }
        return document;
    }

    public static JsonObject Variants(string source)
    {
        var variants = new JsonObject();
        foreach (var variant in Regex.Split(source.Trim(), @"[,\s]+").Where(value => value.Length > 0))
        {
            var parts = variant.Split(':');
            if (parts.Length != 2 || !Regex.IsMatch(parts[0], @"^[A-Za-z0-9_.-]+$") ||
                !decimal.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out var weight) ||
                weight is < 0 or > 100)
                throw new ArgumentException("Enter variants in name:weight format, separated by commas.");
            variants.Add(parts[0], weight);
        }
        return variants;
    }

    public static IReadOnlyDictionary<string, string> BuildFiles(JsonObject project, string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern) || Path.IsPathRooted(pattern))
            throw new ArgumentException("Enter a path relative to the repository.");
        var repository = ProjectOperations.Text(project, "repoPath");
        if (!Directory.Exists(repository))
            throw new DirectoryNotFoundException("Choose an existing repository directory.");
        var root = Path.GetFullPath(repository);
        var environments = Environments(project).ToArray();
        if (environments.Length > 1 && !pattern.Contains("{env}", StringComparison.Ordinal))
            throw new ArgumentException("Use {env} in the path for multiple environments.");

        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var environment in environments)
        {
            var name = ProjectOperations.Text(environment, "name", ProjectOperations.Text(environment, "url"));
            var slug = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
            var path = Path.GetFullPath(pattern.Replace("{env}", slug.Length == 0 ? "default" : slug), root);
            var relative = Path.GetRelativePath(root, path);
            if (Path.IsPathRooted(relative) || relative == "." || relative == ".." ||
                relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]).Any(segment =>
                    segment.Equals(".git", StringComparison.OrdinalIgnoreCase)) ||
                !Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Flag output must be a JSON file inside the working tree.");
            var folder = root;
            foreach (var segment in relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]))
            {
                folder = Path.Combine(folder, segment);
                if (File.Exists(folder) || Directory.Exists(folder))
                    if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint))
                        throw new IOException("Flag output cannot use a symbolic link.");
            }
            if (!files.TryAdd(path, Document(project, ProjectOperations.Text(environment, "id")).ToJsonString(Formatting) + "\n"))
                throw new ArgumentException("Two environments resolve to the same filename.");
        }
        return files;
    }

    public static void WriteFiles(IReadOnlyDictionary<string, string> files)
    {
        foreach (var (path, content) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, content);
                File.Move(temporary, path, overwrite: true);
            }
            finally { File.Delete(temporary); }
        }
    }
}
