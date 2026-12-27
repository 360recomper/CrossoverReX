using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MKVSDCLauncher;

/// <summary>
/// Mod packs: extra fighters and the like. A pack is a zip or folder in the game's own DLC layout: packages (*.xxx) plus
/// small add-on files named "Something__Xe-MK8Game.ini" / "Something__MK8Game.eng" whose "+key=value" lines are added to the
/// game's settings and text. Packs hold no files of the game itself: the merged copies are made here, on the player's PC, from
/// the player's own disc files, into modpacks\.built, and the game gets that folder as mods_root. The disc files and the
/// player's mods folder are never changed.
/// </summary>
public static class ModPacks
{
    public sealed record Pack(string Id, string Name, string About, bool Enabled);
    sealed class Info { public string Name { get; set; } = ""; public string About { get; set; } = ""; }

    static readonly string[] Languages = { "eng", "fra", "ger", "ita", "spa" };
    static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase) { ".xxx", ".ini", ".eng", ".fra", ".ger", ".ita", ".spa", ".json", ".wav", ".wmv" };
    static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    const long MaxFile = 512L << 20;

    public static string Root => Path.Combine(Paths.Root, "modpacks");
    static string Built => Path.Combine(Root, ".built");

    public static List<Pack> List()
    {
        var off = Config.Load().DisabledPacks;
        if (!Directory.Exists(Root)) return new();
        return Directory.GetDirectories(Root).Where(d => !Path.GetFileName(d).StartsWith('.')).OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
            .Select(d => { var id = Path.GetFileName(d); var i = ReadInfo(d); return new Pack(id, i.Name.Length > 0 ? i.Name : id, i.About, !off.Contains(id, StringComparer.OrdinalIgnoreCase)); }).ToList();
    }

    static Info ReadInfo(string dir)
    {
        try { return JsonSerializer.Deserialize<Info>(File.ReadAllText(Path.Combine(dir, "mod.json")), Json) ?? new(); }
        catch { return new(); }
    }

    public static void SetEnabled(string id, bool on)
    {
        var c = Config.Load();
        c.DisabledPacks.RemoveAll(p => p.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (!on) c.DisabledPacks.Add(id);
        c.Save();
    }

    public static void Remove(string id)
    {
        if (id.Length == 0 || id != Path.GetFileName(id) || id.StartsWith('.')) return;
        var dir = Path.Combine(Root, id);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        SetEnabled(id, true);
    }

    public sealed record Added(string Id, string Name);

    /// <summary>One file of a zip or folder that belongs in a pack: the folders above it, its name, how to read it.</summary>
    sealed record Item(string[] Dirs, string Name, long Size, uint? Crc, Func<Stream> Open)
    {
        public bool IsInfo => Name.Equals("mod.json", StringComparison.OrdinalIgnoreCase);
        /// <summary>What makes a pack a pack: a game package or an add-on text file.</summary>
        public bool IsContent => Name.EndsWith(".xxx", StringComparison.OrdinalIgnoreCase) || Name.Contains("__");
    }

    // Beside the packs while some are added; names with a dot in front are never packs.
    static string Fresh => Path.Combine(Root, ".new");
    static string Journal => Path.Combine(Root, ".adding");
    const string OldPrefix = ".old-";
    const string Damaged = "This zip file is damaged or not complete. Download it again.";
    static int adding;

    /// <summary>A pack is being added right now.</summary>
    public static bool Adding => Volatile.Read(ref adding) != 0;

    /// <summary>
    /// Adds what a zip or a folder holds; a pack of the same name replaces the earlier one, others are never touched.
    /// - mod.json and the packages at the top: one pack, named after the zip.
    /// - Folders that each hold a mod.json (a bundle): every folder becomes a pack of its own, named after the folder.
    /// One folder around the whole thing does not matter. All or nothing: everything is unpacked and checked in modpacks\.new
    /// first, then the folders are swapped; when that fails half-way (or the launcher is closed), the earlier packs come back.
    /// </summary>
    public static List<Added> Add(string source, IProgress<(string Name, double Part)>? progress = null, CancellationToken ct = default)
    {
        if (Interlocked.Exchange(ref adding, 1) != 0) throw new InvalidOperationException("Another mod pack is still being added.");
        try
        {
            Directory.CreateDirectory(Root);
            using var alone = Lock() ?? throw new IOException("Another launcher window is adding a mod pack. Wait until it is done.");
            CleanUp();
            try
            {
                bool folder = Directory.Exists(source);
                using var zip = folder ? null : OpenZip(source);
                var packs = Layout(zip != null ? ZipItems(zip) : FolderItems(source), folder ? new DirectoryInfo(source).Name : Path.GetFileNameWithoutExtension(source));
                Unpack(packs, progress, ct);
                Swap(packs.Select(p => p.Id).ToList());
                return packs.Select(p => { var i = ReadInfo(Path.Combine(Root, p.Id)); return new Added(p.Id, i.Name.Length > 0 ? i.Name : p.Id); }).ToList();
            }
            finally { TryDelete(Fresh); }
        }
        finally { Volatile.Write(ref adding, 0); }
    }

    /// <summary>At the launcher's start: finishes what a launcher closed while adding packs left behind.</summary>
    public static void Tidy()
    {
        try
        {
            if (!Directory.Exists(Root)) return;
            using var alone = Lock();
            if (alone != null) CleanUp();
        }
        catch (Exception ex) { NativeRenderer.Log("mod packs: could not tidy up: " + ex.Message); }
    }

    static FileStream? Lock()
    {
        try { return new FileStream(Path.Combine(Root, ".lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose); }
        catch (IOException) when (File.Exists(Path.Combine(Root, ".lock"))) { return null; }
    }

    static string Clean(string name)
    {
        var id = Regex.Replace(name, @"[^\w\- ]", "_").Trim();
        return id.Length == 0 ? "pack" : id;
    }

    static ZipArchive OpenZip(string file)
    {
        try { return ZipFile.OpenRead(file); }
        catch (InvalidDataException) { throw new InvalidDataException(Damaged); }
    }

    /// <summary>Only the kinds of files a pack may hold; programs are never unpacked. Only the plain file name is used later, so
    /// nothing can be written outside a pack's folder.</summary>
    static bool Wanted(string name) =>
        name.Length > 0 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !name.StartsWith("._") && Allowed.Contains(Path.GetExtension(name)) &&
        (!name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || name.Equals("mod.json", StringComparison.OrdinalIgnoreCase));

    static List<Item> ZipItems(ZipArchive zip)
    {
        var items = new List<Item>();
        foreach (var e in zip.Entries)
        {
            var parts = e.FullName.Replace('\\', '/').Split('/');
            if (Wanted(parts[^1])) items.Add(new Item(parts[..^1].Where(d => d is not ("" or ".")).ToArray(), parts[^1], e.Length, e.Crc32, e.Open));
        }
        return items;
    }

    static List<Item> FolderItems(string folder)
    {
        List<Item> Read(bool deep) => Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = deep, AttributesToSkip = FileAttributes.ReparsePoint })
            .Where(f => Wanted(Path.GetFileName(f)))
            .Select(f => new Item(Path.GetRelativePath(folder, f).Split('\\')[..^1], Path.GetFileName(f), new FileInfo(f).Length, null, () => File.OpenRead(f)))
            .Where(i => !i.Dirs.Any(d => d.StartsWith('.'))).ToList();
        // A folder that is a pack itself: only what lies directly in it.
        var top = Read(false);
        return top.Any(i => i.IsContent) ? top : Read(true);
    }

    static List<(string Id, List<Item> Files)> Layout(List<Item> files, string name)
    {
        // Not the folders around the whole thing.
        int d = 0;
        while (!files.Any(f => f.Dirs.Length == d) && files.Select(f => f.Dirs[d]).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1 &&
               !files.Any(f => f.IsInfo && f.Dirs.Length == d + 1)) d++;

        var packs = new List<(string Id, List<Item> Files)>();
        if (!files.Any(f => f.IsInfo && f.Dirs.Length == d + 1))
        {
            if (!files.Any(f => f.IsContent)) throw new InvalidDataException("This is not a mod pack: it has no game packages (.xxx) and no add-on text files.");
            if (files.Count(f => f.IsInfo) > 1) throw new InvalidDataException("This zip holds several mod packs, but not in one folder each.");
            packs.Add((Clean(name), files));
        }
        else
        {
            if (files.FirstOrDefault(f => f.Dirs.Length == d && f.IsContent) is { } loose)
                throw new InvalidDataException($"This zip holds several mod packs, but {loose.Name} is in none of their folders.");
            foreach (var g in files.Where(f => f.Dirs.Length > d).GroupBy(f => f.Dirs[d], StringComparer.OrdinalIgnoreCase))
            {
                var own = g.ToList();
                if (g.Key == ".." || !own.Any(f => f.IsInfo && f.Dirs.Length == d + 1)) throw new InvalidDataException($"The folder \"{g.Key}\" in this zip is not a mod pack: it has no mod.json.");
                if (!own.Any(f => f.IsContent)) throw new InvalidDataException($"The folder \"{g.Key}\" in this zip is not a mod pack: it has no game packages (.xxx) and no add-on text files.");
                packs.Add((Clean(g.Key), own));
            }
            if (packs.GroupBy(p => p.Id, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } twice)
                throw new InvalidDataException($"This zip holds the mod pack \"{twice.Key}\" twice.");
        }
        if (files.FirstOrDefault(f => f.Size > MaxFile) is { } big) throw new InvalidDataException($"{big.Name} is too large for a mod pack.");
        return packs;
    }

    static void Unpack(List<(string Id, List<Item> Files)> packs, IProgress<(string, double)>? progress, CancellationToken ct)
    {
        long total = Math.Max(1, packs.Sum(p => p.Files.Sum(f => f.Size))), done = 0;
        long free = Setup.FreeBytes(Root);
        if (free >= 0 && free < total + (64L << 20))
            throw new IOException($"Not enough free space: this needs about {total / 1048576.0 + 64:0} MB, {free / 1048576.0:0} MB are free.");
        var buf = new byte[1 << 18];
        long told = 0;
        foreach (var (id, files) in packs)
        {
            var dir = Path.Combine(Fresh, id);
            Directory.CreateDirectory(dir);
            // The one at the top of the pack counts, not one further down.
            foreach (var f in files.OrderByDescending(f => f.Dirs.Length))
            {
                long got = 0; uint crc = 0;
                try
                {
                    using var from = f.Open();
                    using var to = File.Create(Path.Combine(dir, f.Name));
                    for (int n; (n = from.Read(buf, 0, buf.Length)) > 0;)
                    {
                        ct.ThrowIfCancellationRequested();
                        got += n;
                        if (got > f.Size) break;
                        if (f.Crc != null) crc = Crc32(crc, buf.AsSpan(0, n));
                        to.Write(buf, 0, n);
                        if (Environment.TickCount64 - told < 50) continue;   // the window has more to do than drawing this
                        told = Environment.TickCount64;
                        progress?.Report((id, (double)(done + got) / total));
                    }
                }
                catch (InvalidDataException) { got = -1; }
                // .NET does not compare a zip's checksums itself.
                if (got != f.Size || f.Crc is { } want && want != crc) throw new InvalidDataException($"{Damaged} ({f.Name})");
                done += f.Size;
            }
        }
        ct.ThrowIfCancellationRequested();
    }

    static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(i => { uint c = (uint)i; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ c >> 1 : c >> 1; return c; }).ToArray();
    static uint Crc32(uint crc, ReadOnlySpan<byte> data)
    {
        var t = CrcTable;
        crc = ~crc;
        foreach (byte b in data) crc = t[(byte)crc ^ b] ^ crc >> 8;
        return ~crc;
    }

    /// <summary>Puts modpacks\.new\&lt;id&gt; in place. The journal (the folder for the old ones, then "new" or "old" and the id per line) is
    /// there from the first move to the last one.</summary>
    static void Swap(List<string> ids)
    {
        var old = Path.Combine(Root, OldPrefix + DateTime.Now.Ticks);
        Directory.CreateDirectory(old);
        File.WriteAllLines(Journal, ids.Select(id => (Directory.Exists(Path.Combine(Root, id)) ? "old " : "new ") + id).Prepend(Path.GetFileName(old)));
        try
        {
            foreach (var id in ids)
            {
                var dir = Path.Combine(Root, id);
                if (Directory.Exists(dir)) Disk.MoveFolder(dir, Path.Combine(old, id));
                Disk.MoveFolder(Path.Combine(Fresh, id), dir);
            }
            File.Delete(Journal);
        }
        catch { Undo(); throw; }
        TryDelete(old);
    }

    /// <summary>Back to how it was before the packs in the journal were put in place.</summary>
    static void Undo()
    {
        var lines = File.ReadAllLines(Journal);
        foreach (var line in lines.Skip(1).Where(l => l.Length > 4))
        {
            var id = line[4..];
            var dir = Path.Combine(Root, id);
            if (line.StartsWith("new ")) { Disk.DeleteFolder(dir); continue; }
            var kept = Path.Combine(Root, lines[0], id);
            if (!Directory.Exists(kept)) continue;   // never moved
            Disk.DeleteFolder(dir);
            Disk.MoveFolder(kept, dir);
        }
        File.Delete(Journal);
    }

    static void CleanUp()
    {
        if (File.Exists(Journal)) Undo();
        TryDelete(Fresh);
        foreach (var d in Directory.GetDirectories(Root, OldPrefix + "*")) TryDelete(d);
    }

    static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { /* in use: next time */ }
    }

    /// <summary>Makes modpacks\.built from the packs that are on. Returns what to add to the game's command line (none: no packs).</summary>
    public static string[] Prepare()
    {
        var packs = List().Where(p => p.Enabled).Select(p => Path.Combine(Root, p.Id)).ToList();
        if (Directory.Exists(Built)) Directory.Delete(Built, true);
        if (packs.Count == 0) return Array.Empty<string>();
        Directory.CreateDirectory(Built);
        // mods_root is one folder: the player's own loose mods come along.
        if (Directory.Exists(Paths.Mods)) CopyTree(Paths.Mods, Built);
        var update = Path.Combine(Built, "update");
        if (Directory.Exists(Paths.Update)) CopyTree(Paths.Update, update);

        var sizes = new SortedDictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        Directory.CreateDirectory(Path.Combine(Built, "Asset"));
        foreach (var f in packs.SelectMany(p => Directory.EnumerateFiles(p, "*.xxx")))
        {
            var to = Path.Combine(Built, "Asset", Path.GetFileName(f));
            LinkOrCopy(f, to);
            sizes[@"Asset\" + Path.GetFileName(f)] = new FileInfo(to).Length;
        }
        // A fighter's name call (<fighter>_name.wav): read by the program itself, so it has no place in the game's file list.
        foreach (var f in packs.SelectMany(p => Directory.EnumerateFiles(p, "*.wav"))) LinkOrCopy(f, Path.Combine(Built, "Asset", Path.GetFileName(f)));
        // A fighter's arcade ending (end_<fighter>.wmv): it goes beside the game's own movies and into its file list (the game opens nothing else).
        foreach (var f in packs.SelectMany(p => Directory.EnumerateFiles(p, "*.wmv")))
        {
            Directory.CreateDirectory(Path.Combine(Built, "Movies"));
            LinkOrCopy(f, Path.Combine(Built, "Movies", Path.GetFileName(f)));
            sizes[@"Movies\" + Path.GetFileName(f)] = new FileInfo(f).Length;
        }

        void Merge(string relative, string inner)
        {
            var adds = packs.SelectMany(p => Directory.EnumerateFiles(p, "*__" + inner)).SelectMany(Additions).ToList();
            if (adds.Count == 0) return;
            var target = Path.Combine(Built, relative);
            var from = File.Exists(target) ? target : Path.Combine(Paths.Assets, relative);
            if (!File.Exists(from)) return;
            var data = MergeInto(File.ReadAllBytes(from), inner, adds, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, data);
            sizes[relative] = data.Length;
            // The game reads its menu text from the title update's copy.
            var tu = Path.Combine(update, relative);
            if (File.Exists(tu)) File.WriteAllBytes(tu, MergeInto(File.ReadAllBytes(tu), inner, adds, "update " + relative));
        }
        Merge(@"Config\Coalesced.ini", "Xe-MK8Game.ini");
        foreach (var l in Languages) Merge($@"Localization\Coalesced.{l}", $"MK8Game.{l}");

        var toc = Path.Combine(Built, "Xbox360TOC.txt");
        var tocFrom = File.Exists(toc) ? toc : Path.Combine(Paths.Assets, "Xbox360TOC.txt");
        if (File.Exists(tocFrom)) File.WriteAllText(toc, Toc(File.ReadAllText(tocFrom, Encoding.Latin1), sizes), Encoding.Latin1);

        var args = new List<string> { "--mods_root=" + Built };
        if (Directory.Exists(update)) args.Add("--update_data_root=" + update);
        return args.ToArray();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool CreateHardLinkW(string to, string from, IntPtr security);

    /// <summary>The same file under a second name (packs are large and the game only reads them); a copy where the drive can't do that.</summary>
    static void LinkOrCopy(string from, string to)
    {
        // Never write into an existing file here: it may be a link to another pack's.
        if (File.Exists(to)) File.Delete(to);
        if (!CreateHardLinkW(to, from, IntPtr.Zero)) File.Copy(from, to, true);
    }

    static void CopyTree(string from, string to)
    {
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var t = Path.Combine(to, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(t)!);
            File.Copy(f, t, true);
        }
    }

    /// <summary>The "+key=value" lines with their section.</summary>
    static IEnumerable<(string Section, string Line)> Additions(string file)
    {
        var section = "";
        foreach (var raw in File.ReadAllLines(file, Encoding.Latin1))
        {
            var line = raw.Trim();
            if (line.StartsWith('[')) section = line.Trim('[', ']');
            else if (line.StartsWith('+') && line.IndexOf('=') > 1)   // anything else is no setting and no text
            {
                // Renamed between the DLC prototypes and the retail game.
                yield return (section == "DownloadContentID" ? "Player.DownloadContentID" : section, line[1..]);
                // Her fight name asks for the text itself, not for the key.
                if (line.StartsWith("+harleyquinn=")) yield return (section, "HARLEY QUINN=" + line[(line.IndexOf('=') + 1)..]);
            }
        }
    }

    /// <summary>Coalesced file: big-endian count, then length-prefixed strings in pairs (path, text), Latin-1 with a 0 at the end.</summary>
    static byte[] MergeInto(byte[] data, string inner, List<(string Section, string Line)> adds, string what)
    {
        var strings = new List<byte[]>();
        int at = 4, count = Be(data, 0);
        for (int i = 0; i < count; i++)
        {
            int size = Be(data, at);
            if (size < 0 || at + 4 + (long)size > data.Length) throw new InvalidDataException($"{what} is damaged.");
            strings.Add(data.AsSpan(at + 4, size).ToArray());
            at += 4 + size;
        }
        if (at != data.Length) throw new InvalidDataException($"{what} has an unexpected layout.");
        int k = -1;
        for (int i = 0; i + 1 < strings.Count; i += 2)
            if (Encoding.Latin1.GetString(strings[i]).TrimEnd('\0').EndsWith("\\" + inner, StringComparison.OrdinalIgnoreCase)) { k = i; break; }
        if (k < 0) throw new InvalidDataException($"{inner} was not found in {what}.");
        var text = Encoding.Latin1.GetString(strings[k + 1]);
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        foreach (var (section, line) in adds)
        {
            var m = Regex.Match(text, @"^\[" + Regex.Escape(section) + @"\]\r?\n", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            if (!m.Success)
            {
                // Game text: a new fighter brings a section of its own (Movelist.<name>). Settings sections must exist.
                if (section.Length == 0 || inner.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"The section [{section}] is missing in {what}.");
                text = text.TrimEnd('\0', '\r', '\n') + newline + newline + $"[{section}]" + newline + line + newline + "\0";
                continue;
            }
            // After the section's last line, so existing entries keep their order.
            var end = new Regex(@"\r?\n(?=\r?\n|\[|\x00|\z)").Match(text, m.Index + m.Length - 1);
            // Game text has one line per key: a pack's line takes the place of an existing one. Settings (.ini) are lists.
            int stop = end.Success ? end.Index : text.Length;
            if (!inner.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
            {
                var old = new Regex(@"(?<=\n)" + Regex.Escape(line[..(line.IndexOf('=') + 1)]) + @"[^\r\n\x00]*", RegexOptions.IgnoreCase).Match(text, m.Index);
                if (old.Success && old.Index < stop) { text = text.Remove(old.Index, old.Length).Insert(old.Index, line); continue; }
            }
            text = text.Insert(end.Success ? end.Index : text.TrimEnd('\0', '\r', '\n').Length, newline + line);
        }
        strings[k + 1] = Encoding.Latin1.GetBytes(text);
        using var o = new MemoryStream();
        void Int(int v) => o.Write(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });
        Int(strings.Count);
        foreach (var s in strings) { Int(s.Length); o.Write(s); }
        return o.ToArray();
    }

    static int Be(byte[] d, int o) => d.Length < o + 4 ? throw new InvalidDataException("A game text file is damaged.") : d[o] << 24 | d[o + 1] << 16 | d[o + 2] << 8 | d[o + 3];

    /// <summary>The game's file list with the new sizes; new files go at the end.</summary>
    static string Toc(string text, SortedDictionary<string, long> sizes)
    {
        var lines = new List<string>();
        foreach (var line in text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n'))
        {
            var part = line.Split(' ');
            if (part.Length > 3 && part[3].Length > 3 && sizes.Remove(part[3][3..], out var size)) part[0] = size.ToString();
            lines.Add(string.Join(' ', part));
        }
        lines.AddRange(sizes.Select(s => $@"{s.Value} 0 0 ..\{s.Key} 0"));
        return string.Join("\r\n", lines) + "\r\n";
    }
}
