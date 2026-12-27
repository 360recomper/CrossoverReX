using System.Text;

namespace MKVSDCLauncher;

/// <summary>Minimal key = value editor for mkvsdc.toml: only the keys it is asked to set change, every other line
/// (comments, paths, the F4 menu's settings) stays as it is.</summary>
public class Toml
{
    readonly List<string> lines;
    public Toml() => lines = File.Exists(Paths.Toml) ? File.ReadAllLines(Paths.Toml).ToList() : new();

    /// <summary>Top-level keys only, as the game reads them: up to the first [table].</summary>
    int Find(string key) =>
        lines.FindIndex(0, Top, l =>
        {
            var t = l.TrimStart();
            return !t.StartsWith('#') && t.StartsWith(key, StringComparison.Ordinal) && t[key.Length..].TrimStart().StartsWith('=');
        });

    /// <summary>How many lines stand before the first [table].</summary>
    int Top => lines.FindIndex(l => l.TrimStart().StartsWith('[')) is var i && i >= 0 ? i : lines.Count;

    public string? Get(string key)
    {
        int i = Find(key);
        if (i < 0) return null;
        var v = lines[i][(lines[i].IndexOf('=') + 1)..].Trim();
        if (!v.StartsWith('"')) return (v.IndexOf('#') is var hash && hash >= 0 ? v[..hash] : v).Trim();
        // A "..." value is a TOML basic string: undo the escapes SetStr writes; a comment may follow it.
        var s = new StringBuilder();
        for (int k = 1; k < v.Length && v[k] != '"'; k++) s.Append(v[k] == '\\' && k + 1 < v.Length ? v[++k] : v[k]);
        return s.ToString();
    }

    public int GetInt(string key, int def) => int.TryParse(Get(key), out var v) ? v : def;
    public bool GetBool(string key, bool def) => Get(key) is { } s ? s == "true" : def;
    public string GetStr(string key, string def) => Get(key) ?? def;

    public void Set(string key, string rawValue)
    {
        int i = Find(key);
        var line = $"{key} = {rawValue}";
        if (i >= 0) lines[i] = line; else lines.Insert(Top, line);
    }
    public void Set(string key, int v) => Set(key, v.ToString());
    public void Set(string key, bool v) => Set(key, v ? "true" : "false");
    /// <summary>Escaped: a raw backslash (a Windows path) or quote is invalid TOML, and the game then drops the whole
    /// file (every setting at its default; player report 2026-11-12).</summary>
    public void SetStr(string key, string v) => Set(key, "\"" + v.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"");

    /// <summary>Written beside it first, so a write that fails never leaves half a file.</summary>
    public void Save()
    {
        var tmp = Paths.Toml + ".tmp";
        File.WriteAllText(tmp, string.Join(Environment.NewLine, lines) + Environment.NewLine, new UTF8Encoding(false));
        Disk.Move(tmp, Paths.Toml, true);
    }
}
