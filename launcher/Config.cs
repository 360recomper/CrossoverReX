using System.Text.Json;

namespace MKVSDCLauncher;

/// <summary>All paths are relative to the folder holding the launcher exe (the play folder with mkvsdc.exe).</summary>
public static class Paths
{
    public static readonly string Root =
        Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
    /// <summary>add_executable(mkvsdc ...) in CMakeLists.txt.</summary>
    public static string GameExe => Path.Combine(Root, "mkvsdc.exe");
    /// <summary>A plain x86-64 build, if a release ever ships two exes (Cpu.GameExeForThisCpu picks one). None so far.</summary>
    public static string CompatExe => Path.Combine(Root, "mkvsdc_compat.exe");
    /// <summary>The game DLL: the native renderer is compiled into it, not into the exe (cmake/native_renderer.cmake).</summary>
    public static string GameDll => Path.Combine(Root, "mkvsdc_MMADLLzf_xex.dll");
    public static string Config => Path.Combine(Root, "launcher.json");

    /// <summary>The SDK loads "&lt;app name&gt;.toml" beside the exe (rex_app.cpp); the app name is "mkvsdc" (src/mkvsdc_app.h).</summary>
    public static string Toml => Path.Combine(Root, "mkvsdc.toml");
    public static bool IsInstalled => File.Exists(GameExe);

    static string TomlPath(string key, string fallback)
    {
        try { var m = new MKVSDCLauncher.Toml().Get(key); if (!string.IsNullOrWhiteSpace(m)) return Path.TrimEndingDirectorySeparator(Path.GetFullPath(m, Root)); }
        catch { }
        return fallback;
    }

    /// <summary>The game files (the extracted disc): game_data_root from mkvsdc.toml, else assets\ next to the exe
    /// (MkvsdcApp::OnConfigurePaths uses the same default).</summary>
    public static string Assets => TomlPath("game_data_root", Path.Combine(Root, "assets"));
    /// <summary>Saves and DLC: user_data_root from mkvsdc.toml, else userdata\ next to the exe. NOTE: the game's own default
    /// without the cvar is the per-user app folder (SDK), so only trust this for writing when the toml sets it.</summary>
    public static string UserData => TomlPath("user_data_root", Path.Combine(Root, "userdata"));
    /// <summary>Setup is done once the disc's default.xex is in the game files.</summary>
    public static bool AssetsReady => File.Exists(Path.Combine(Assets, "default.xex")) && TitleUpdate.Installed;
    /// <summary>The title update's files (update: in the game). MkvsdcApp::OnConfigurePaths looks beside the game files.</summary>
    public static string Update => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(Assets)) ?? Root, "update");

    /// <summary>The game's mods folder: the SDK's mods_root from mkvsdc.toml when set, else mods\ next to the exe. Loose
    /// files; mod packs are ModPacks.</summary>
    public static string Mods => TomlPath("mods_root", Path.Combine(Root, "mods"));
}

/// <summary>launcher.json next to the exe: launcher-only state (the game's own settings live in mkvsdc.toml).</summary>
public class Config
{
    /// <summary>Ask for a newer release when the launcher starts. Only read when Updater.Enabled.</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>Mod packs that are installed but switched off (ModPacks).</summary>
    public List<string> DisabledPacks { get; set; } = new();

    static readonly JsonSerializerOptions Opts = new() { WriteIndented = true };

    public static Config Load()
    {
        try { return JsonSerializer.Deserialize<Config>(File.ReadAllText(Paths.Config)) ?? new(); }
        catch { return new(); }
    }

    public void Save() => File.WriteAllText(Paths.Config, JsonSerializer.Serialize(this, Opts));
}
