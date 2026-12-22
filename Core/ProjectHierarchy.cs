using System.Text.Json.Nodes;

namespace ProdKeeper.Core;

internal sealed class ProjectHierarchy
{
    private readonly Dictionary<string, JsonObject> projects;
    private readonly ILookup<string, JsonObject> children;

    public ProjectHierarchy(IEnumerable<JsonObject> ordered)
    {
        var items = ordered.ToArray();
        projects = items.ToDictionary(Id);
        children = items.ToLookup(p => CanParent(Id(p), Parent(p)) ? Parent(p) : "");
    }

    private static string Id(JsonObject item) => (string)item["id"]!;
    public static string Parent(JsonObject item) => (string?)item["parentId"] ?? "";
    public IEnumerable<JsonObject> Roots => children[""];
    public int ChildCount(string id) => children[id].Count();

    public bool CanParent(string id, string parent)
    {
        var seen = new HashSet<string> { id };
        while (parent.Length > 0)
        {
            if (!seen.Add(parent) || !projects.TryGetValue(parent, out var item))
                return false;
            parent = Parent(item);
        }
        return true;
    }

    public string Path(string id) => string.Join(" / ", Breadcrumbs(id).Select(part => part.Name));

    public IEnumerable<(string Id, string Name)> Breadcrumbs(string id)
    {
        var parts = new Stack<(string Id, string Name)>();
        var seen = new HashSet<string>();
        while (seen.Add(id) && projects.TryGetValue(id, out var item))
        {
            parts.Push((id, (string?)item["name"] ?? ""));
            id = Parent(item);
        }
        return parts;
    }

    public IEnumerable<(JsonObject Project, int Depth)> Branch(JsonObject root)
    {
        var pending = new Stack<(JsonObject, int)>();
        pending.Push((root, 0));
        while (pending.TryPop(out var next))
        {
            yield return next;
            foreach (var child in children[Id(next.Item1)].Reverse())
                pending.Push((child, next.Item2 + 1));
        }
    }

    public void SetParent(JsonObject project, string parent)
    {
        if (!CanParent(Id(project), parent))
            throw new InvalidOperationException("Choose a parent outside this project's own branch.");
        if (parent.Length == 0)
            project.Remove("parentId");
        else
            project["parentId"] = parent;
    }
}
