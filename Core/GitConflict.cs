using System.Text;
using System.Text.RegularExpressions;

namespace ProdKeeper.Core;

internal sealed class GitConflict
{
    private readonly string path;
    private readonly string original;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    internal sealed record Block(int Start, int Length, string Current, string Incoming);
    internal List<Block> Blocks { get; } = [];

    internal GitConflict(string root, string file)
    {
        path = Path.Combine(root, file);
        if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("Resolve this missing file or link externally, then mark it resolved.");
        original = Utf8.GetString(File.ReadAllBytes(path));
        if (original.Contains('\0'))
            throw new InvalidOperationException("Binary files require an external editor.");
        var markers = Regex.Matches(original, @"(?m)^(?:\uFEFF)?(?<mark><{7,}|\|{7,}|={7,}|>{7,})(?: [^\r\n]*)?\r?(?:\n|$)");
        for (var i = 0; i < markers.Count; i++)
        {
            var start = markers[i];
            if (start.Groups["mark"].Value[0] != '<') continue;
            var from = start.Index + start.Length;
            if (++i >= markers.Count) break;
            var current = original[from..markers[i].Index];
            if (markers[i].Groups["mark"].Value[0] == '|' && ++i >= markers.Count) break;
            if (markers[i].Groups["mark"].Value[0] != '=') break;
            from = markers[i].Index + markers[i].Length;
            if (++i >= markers.Count || markers[i].Groups["mark"].Value[0] != '>') break;
            var end = markers[i];
            var offset = start.Index + (start.Value.StartsWith('\uFEFF') ? 1 : 0);
            Blocks.Add(new(offset, end.Index + end.Length - offset, current, original[from..end.Index]));
        }
        if (Blocks.Count == 0 || Blocks.Count != markers.Count(m => m.Groups["mark"].Value[0] == '<'))
            throw new InvalidOperationException("No supported text conflict markers. Edit externally or mark the saved file resolved.");
    }

    internal void Save(int[] choices)
    {
        if (choices.Length != Blocks.Count || choices.Any(c => c is < 0 or > 2))
            throw new InvalidOperationException("Choose a resolution for every conflict.");
        var result = new StringBuilder(original);
        for (var i = Blocks.Count - 1; i >= 0; i--)
        {
            var block = Blocks[i];
            result.Remove(block.Start, block.Length).Insert(block.Start, choices[i] switch
            {
                0 => block.Current, 1 => block.Incoming, _ => block.Current + block.Incoming
            });
        }
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) ||
            Utf8.GetString(File.ReadAllBytes(path)) != original)
            throw new InvalidOperationException("File changed. Reopen the conflict editor.");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, result.ToString(), Utf8);
            File.Replace(temp, path, null);
        }
        finally { File.Delete(temp); }
    }
}
