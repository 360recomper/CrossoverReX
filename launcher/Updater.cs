using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MKVSDCLauncher;

/// <summary>
/// Update check + in-place update from the GitHub release. Only program files are replaced (game\*.exe|dll, the launcher,
/// top-level docs, licenses); never mkvsdc.toml, assets, userdata, mods or launcher.json. Replaced files are moved
/// to update-backups\&lt;time&gt;-to-v&lt;tag&gt;\ first. The running launcher is renamed into the backup (Windows allows renaming
/// a running exe), so the caller restarts it afterwards.
/// </summary>
public static class Updater
{
    /// <summary>THE updater switch. false = the launcher makes no network call, the Play page shows no update controls, and
    /// --update only applies a local --zip.</summary>
    public const bool Enabled = true;
    /// <summary>GitHub repo ("owner/name") that holds the releases; /releases/latest skips pre-releases. The only place it is named.
    /// v0.2.1 and older ask for the old name MKvsDCReX, which GitHub forwards here: never create a repo with that name.</summary>
    public const string Repo = "360recomper/CrossoverReX";
    public const string ReleasesPage = "https://github.com/" + Repo + "/releases/latest";
    const string Api = "https://api.github.com/repos/" + Repo + "/releases/latest";
    public const string LauncherName = Branding.LauncherExe;
    public static string BackupRoot => Path.Combine(Paths.Root, "update-backups");
    static string DownloadDir => Path.Combine(Paths.Root, "update-download");

    public record Asset(string Name, long Size, string Url, string? Sha256);
    public record Release(string Tag, string Name, string Page, Asset? Game)
    {
        public string Version => Tag.TrimStart('v', 'V');
        public bool IsNewer => AppVersion.Newer(Tag, AppVersion.Installed);
    }

    public class Result
    {
        public List<string> Log { get; } = new();
        public string? BackupDir { get; set; }
        /// <summary>Set when the launcher itself was replaced: start this exe and exit.</summary>
        public string? RestartExe { get; set; }
        public int Replaced { get; set; }
    }

    /// <summary>MKvsDC-Recomp-v0.2.0.zip. The digit keeps other zips of a release (mod packs) out.</summary>
    static readonly Regex GameZip = new(@"^MKvsDC-Recomp-v?\d[\w.\-]*\.zip$", RegexOptions.IgnoreCase);
    /// <summary>A download that gets nothing for this long has failed.</summary>
    static readonly TimeSpan Stall = TimeSpan.FromSeconds(60);

    static HttpClient Http(TimeSpan timeout)
    {
        var h = new HttpClient { Timeout = timeout };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("MKVSDC-Launcher/" + AppVersion.Launcher);
        return h;
    }

    public static async Task<Release> FetchLatest(CancellationToken ct = default)
    {
#pragma warning disable CS0162 // unreachable while Enabled is false
        if (!Enabled || Repo.Length == 0) throw new InvalidOperationException("The updater is off: there is no release location yet.");
#pragma warning restore CS0162
        using var http = Http(TimeSpan.FromSeconds(15));
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        using var doc = JsonDocument.Parse(await http.GetStringAsync(Api, ct));
        var r = doc.RootElement;
        Asset? game = null;
        foreach (var a in r.GetProperty("assets").EnumerateArray())
        {
            var name = a.GetProperty("name").GetString() ?? "";
            string? digest = a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
            var sha = digest != null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..].ToLowerInvariant() : null;
            var asset = new Asset(name, a.GetProperty("size").GetInt64(), a.GetProperty("browser_download_url").GetString() ?? "", sha);
            if (GameZip.IsMatch(name)) game = asset;
        }
        return new Release(r.GetProperty("tag_name").GetString() ?? "", r.GetProperty("name").GetString() ?? "",
            r.GetProperty("html_url").GetString() ?? ReleasesPage, game);
    }

    /// <summary>Downloads an asset into update-download\ and checks it against the release's SHA-256 digest.</summary>
    public static async Task<string> Download(Asset a, IProgress<double>? progress, CancellationToken ct)
    {
#pragma warning disable CS0162
        if (!Enabled) throw new InvalidOperationException("The updater is off: there is no release location yet.");
#pragma warning restore CS0162
        if (a.Sha256 == null) throw new InvalidDataException($"{a.Name}: the release lists no SHA-256 digest, so it can't be checked. Download it from the release page instead.");
        Directory.CreateDirectory(DownloadDir);
        var path = Path.Combine(DownloadDir, a.Name);
        if (File.Exists(path) && Sha256(path) == a.Sha256) { progress?.Report(1); return path; }
        using var http = Http(Timeout.InfiniteTimeSpan);
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
        stall.CancelAfter(Stall);
        try
        {
            using var resp = await http.GetAsync(a.Url, HttpCompletionOption.ResponseHeadersRead, stall.Token);
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? a.Size;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(path + ".part");
            var buf = new byte[1 << 16];
            long done = 0; int n;
            while ((n = await src.ReadAsync(buf, stall.Token)) > 0)
            {
                stall.CancelAfter(Stall);
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                done += n;
                if (total > 0) progress?.Report((double)done / total);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException("The download stopped: no answer from the server."); }
        File.Move(path + ".part", path, true);
        var got = Sha256(path);
        if (got != a.Sha256)
        {
            File.Delete(path);
            NativeRenderer.Log($"update: {a.Name} has SHA-256 {got}, the release says {a.Sha256}");
            throw new InvalidDataException("The download did not arrive intact (wrong SHA-256) and was deleted. Try again later.");
        }
        return path;
    }

    public static string Sha256(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Convert.ToHexString(SHA256.HashData(f)).ToLowerInvariant();
    }

    static string Sha256(ZipArchiveEntry e)
    {
        using var s = e.Open();
        return Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
    }

    /// <summary>The files an update may write (paths relative to the install, '/' separated).</summary>
    public static bool IsProgramFile(string rel) =>
        Regex.IsMatch(rel, @"^[^/]+\.(exe|dll|pdb)$", RegexOptions.IgnoreCase)
        || rel.Equals(LauncherName, StringComparison.OrdinalIgnoreCase)
        || rel.Equals("pipelines_seed.bin", StringComparison.OrdinalIgnoreCase)   // native renderer's pipeline seed (1.1.0)
        || (Regex.IsMatch(rel, @"^[^/]+\.(md|html|txt)$", RegexOptions.IgnoreCase) && !rel.Equals("version.txt", StringComparison.OrdinalIgnoreCase))
        || Regex.IsMatch(rel, @"^licenses/[^/]+$", RegexOptions.IgnoreCase);

    /// <summary>mkvsdc.exe from this install is running.</summary>
    public static bool GameRunning() =>
        System.Diagnostics.Process.GetProcessesByName("mkvsdc").Length > 0 ||
        System.Diagnostics.Process.GetProcessesByName("mkvsdc_compat").Length > 0;

    static Version FileVer(string exe)
    {
        var v = FileVersionInfo.GetVersionInfo(exe);
        return new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart, v.FilePrivatePart);
    }

    /// <summary>Antivirus may remove or block this one; the update goes on without it. It only builds the shader cache, and
    /// Play says so if that is needed (ShaderCache.Matches).</summary>
    static bool MayFail(string rel) => rel.Equals(ShaderCache.TranslateTool, StringComparison.OrdinalIgnoreCase);

    static bool Same(string dest, ZipArchiveEntry e, string rel)
    {
        try { return Sha256(dest) == Sha256(e); }
        catch (Exception ex) when (MayFail(rel) && ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Replaces the changed program files of the install with the ones in a release game zip.</summary>
    public static Result Apply(string zipPath, string tag)
    {
        if (GameRunning()) throw new InvalidOperationException("Close the game first.");
        var res = new Result();
        using var alone = Lock() ?? throw new IOException("Another launcher window is installing an update.");
        using var zip = ZipFile.OpenRead(zipPath);
        // The zip may have one top folder; find it from mkvsdc.exe.
        var anchor = zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').EndsWith("mkvsdc.exe", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("Not a game zip (no mkvsdc.exe).");
        var prefix = anchor.FullName.Replace('\\', '/')[..^"mkvsdc.exe".Length];

        var running = Environment.ProcessPath ?? "";
        var plan = new List<(ZipArchiveEntry e, string rel, string dest)>();
        foreach (var e in zip.Entries)
        {
            var full = e.FullName.Replace('\\', '/');
            if (full.EndsWith('/') || !full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var rel = full[prefix.Length..];
            if (rel.Contains("..") || rel.Contains(':') || !IsProgramFile(rel)) continue;
            var dest = Path.Combine(Paths.Root, rel.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(dest) && Same(dest, e, rel)) continue;
            if (rel.Equals(LauncherName, StringComparison.OrdinalIgnoreCase) && File.Exists(dest))
            {
                // Never swap in an older launcher (a newer one may already be installed by hand).
                var probe = Path.Combine(Path.GetTempPath(), $"mkvsdc-launcher-probe-{Environment.ProcessId}.exe");
                e.ExtractToFile(probe, true);
                Version vNew = FileVer(probe), vOld = FileVer(dest);
                File.Delete(probe);
                if (vNew < vOld) { res.Log.Add($"kept {rel} {vOld} (release has {vNew})"); continue; }
            }
            plan.Add((e, rel, dest));
        }

        if (plan.Count == 0)
        {
            res.Log.Add("All program files are already up to date.");
            File.WriteAllText(AppVersion.File, tag.TrimStart('v', 'V') + Environment.NewLine);
            return res;
        }

        var version = tag.TrimStart('v', 'V');
        var backup = Path.Combine(BackupRoot, $"{DateTime.Now:yyyyMMdd-HHmmss}-to-v{version}");
        Directory.CreateDirectory(backup);
        res.BackupDir = backup;
        var log = Path.Combine(backup, "update-log.txt");

        // 1. Everything is unpacked beside its place first. Nothing is replaced yet, so a full disk changes nothing.
        var ready = new List<(string rel, string dest)>();
        try
        {
            foreach (var (e, rel, dest) in plan)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    // Through a stream so the file gets today's time: newer-than checks see the update time.
                    using var src = e.Open();
                    using var dst = File.Create(dest + New);
                    src.CopyTo(dst);
                    dst.Flush(true);   // on the disk before anything is replaced (power cut)
                }
                catch (Exception ex) when (MayFail(rel) && ex is IOException or UnauthorizedAccessException)
                {
                    Drop(dest + New);
                    res.Log.Add($"left out {rel} (antivirus may block it): {ex.Message}");
                    continue;
                }
                ready.Add((rel, dest));
            }
        }
        catch (Exception ex)
        {
            foreach (var p in plan) Drop(p.dest + New);
            res.Log.Add("ERROR: " + ex.Message + " - nothing was replaced");
            Note(log, res.Log);
            throw new IOException(ex.Message + " (nothing was replaced)", ex);
        }

        // 2. Swapped, the launcher last. The journal stands from the first move to the last one; see Finish.
        ready = ready.OrderBy(f => IsLauncher(f.rel)).ToList();
        File.WriteAllLines(Journal, ready.Select(f => f.rel).Prepend(version).Prepend(Path.GetFileName(backup)));
        var done = new List<(string dest, string? bak)>();
        try
        {
            foreach (var (rel, dest) in ready)
            {
                bool had = File.Exists(dest);
                try { Swap(rel, dest, backup, done); }
                catch (Exception ex) when (MayFail(rel) && ex is IOException or UnauthorizedAccessException)
                {
                    // The one from before stays.
                    var (d, bak) = done.LastOrDefault();
                    if (d == dest) { done.RemoveAt(done.Count - 1); if (bak != null) try { Disk.Move(bak, dest, true); } catch { } }
                    Drop(dest + New);
                    res.Log.Add($"left out {rel} (antivirus may block it): {ex.Message}");
                    continue;
                }
                res.Replaced++;
                res.Log.Add((had ? "replaced " : "added    ") + rel);
                if (IsLauncher(rel) && string.Equals(Path.GetFullPath(dest), Path.GetFullPath(running), StringComparison.OrdinalIgnoreCase))
                    res.RestartExe = dest;
            }
        }
        catch (Exception ex)
        {
            res.Log.Add("ERROR: " + ex.Message + " - restoring the old files");
            var lost = new List<string>();
            for (int i = done.Count - 1; i >= 0; i--)
            {
                var (dest, bak) = done[i];
                try { if (bak != null) Disk.Move(bak, dest, true); else File.Delete(dest); }
                catch (Exception no) { lost.Add(Path.GetFileName(dest)); res.Log.Add($"not restored: {dest}: {no.Message}"); }
            }
            foreach (var f in ready) Drop(f.dest + New);
            Drop(Journal);
            res.RestartExe = null;
            Note(log, res.Log);
            throw new IOException(ex.Message + (lost.Count == 0 ? " (old files restored)" :
                $" These old files could not be put back: {string.Join(", ", lost)}. Copy them from update-backups\\{Path.GetFileName(backup)} into the game folder."), ex);
        }
        File.WriteAllText(AppVersion.File, version + Environment.NewLine);
        Drop(Journal);
        res.Log.Add($"Updated to v{version}: {res.Replaced} files, old ones in update-backups\\{Path.GetFileName(backup)}");
        Note(log, res.Log);
        return res;
    }

    const string New = ".new";
    static string Journal => Path.Combine(BackupRoot, ".replacing");
    static bool IsLauncher(string rel) => rel.Equals(LauncherName, StringComparison.OrdinalIgnoreCase);
    static void Drop(string file) { try { File.Delete(file); } catch { } }
    static void Note(string file, IEnumerable<string> lines) { try { File.WriteAllLines(file, lines); } catch { } }

    static FileStream? Lock()
    {
        Directory.CreateDirectory(BackupRoot);
        try { return new FileStream(Path.Combine(BackupRoot, ".lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None); }
        catch (IOException) { return null; }
    }

    /// <summary>The old file into the backup, the new one into its place. done gets the file as soon as the old one is gone.</summary>
    static void Swap(string rel, string dest, string backup, List<(string dest, string? bak)>? done)
    {
        string? bak = null;
        if (File.Exists(dest))
        {
            bak = Path.Combine(backup, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(bak)!);
            Disk.Move(dest, bak, true);   // works for the running launcher too (rename, same volume)
        }
        done?.Add((dest, bak));
        Disk.Move(dest + New, dest);
    }

    /// <summary>At the launcher's start: an update that was cut off while files were being replaced (power cut) is finished, all
    /// new files are there already. True when the launcher itself was replaced now.</summary>
    public static bool Finish()
    {
        try
        {
            if (!File.Exists(Journal) || GameRunning()) return false;
            using var alone = Lock();
            if (alone == null || !File.Exists(Journal)) return false;
            var lines = File.ReadAllLines(Journal);
            bool self = false;
            if (lines.Length > 2 && lines[0] == Path.GetFileName(lines[0]) && lines[0].Length > 0)
            {
                foreach (var rel in lines.Skip(2).Where(r => IsProgramFile(r) && !r.Contains("..") && !r.Contains(':')))
                {
                    var dest = Path.Combine(Paths.Root, rel.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(dest + New)) continue;   // was done
                    Swap(rel, dest, Path.Combine(BackupRoot, lines[0]), null);
                    self |= IsLauncher(rel);
                }
                File.WriteAllText(AppVersion.File, lines[1] + Environment.NewLine);
                NativeRenderer.Log($"update: finished the one to v{lines[1]} that was cut off");
            }
            File.Delete(Journal);
            return self;
        }
        catch (Exception ex) { NativeRenderer.Log("update: could not finish the one that was cut off: " + ex.Message); return false; }
    }

    /// <summary>After a successful update: drop the downloaded zip.</summary>
    public static void CleanDownloads()
    {
        try { if (Directory.Exists(DownloadDir)) Directory.Delete(DownloadDir, true); } catch { }
    }

    /// <summary>
    /// Headless (scripts, tests): --update [--check-only] [--force] [--zip &lt;file&gt; --sha &lt;hex&gt; --tag &lt;vX&gt;].
    /// Without --zip it asks GitHub and downloads the game zip. Log in update-backups\cli-log.txt; exit 0 = ok.
    /// </summary>
    public static int Cli(string[] args)
    {
        string? Opt(string k) { int i = Array.IndexOf(args, k); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        var log = new List<string> { $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {string.Join(' ', args)} (installed v{AppVersion.Installed}, launcher v{AppVersion.Launcher})" };
        int rc = 0;
        try
        {
            string zipPath, tag;
            if (Opt("--zip") is { } z)
            {
                tag = Opt("--tag") ?? throw new ArgumentException("--tag missing");
                var want = (Opt("--sha") ?? throw new ArgumentException("--sha missing")).ToLowerInvariant();
                if (Sha256(z) != want) throw new InvalidDataException("SHA-256 mismatch");
                zipPath = z;
            }
            else
            {
                var rel = FetchLatest().GetAwaiter().GetResult();
                log.Add($"latest {rel.Tag} '{rel.Name}', game zip {rel.Game?.Name} {rel.Game?.Sha256}");
                log.Add(rel.IsNewer ? $"Update available v{rel.Version}" : "Up to date");
                if (args.Contains("--check-only") || (!rel.IsNewer && !args.Contains("--force"))) goto end;
                var g = rel.Game ?? throw new InvalidDataException("release has no game zip");
                zipPath = Download(g, null, CancellationToken.None).GetAwaiter().GetResult();
                log.Add("downloaded + SHA-256 ok: " + zipPath);
                tag = rel.Tag;
            }
            var r = Apply(zipPath, tag);
            log.AddRange(r.Log);
            if (r.RestartExe != null) log.Add("launcher replaced: restart needed");
            if (!args.Contains("--keep-download")) CleanDownloads();
        }
        catch (Exception ex) { log.Add("ERROR: " + ex.Message); rc = 1; }
        end:
        log.Add(rc == 0 ? "OK" : "FAILED");
        Directory.CreateDirectory(BackupRoot);
        File.AppendAllLines(Path.Combine(BackupRoot, "cli-log.txt"), log);
        return rc;
    }
}
