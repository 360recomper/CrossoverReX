namespace MKVSDCLauncher;

/// <summary>Every name the launcher shows or looks for, in one place. The look is drawn at run time
/// (Tabs/Theme.cs); there is no artwork in this launcher.</summary>
public static class Branding
{
    public const string ProductName = "CrossoverReX";
    /// <summary>Caption of the launcher's own message boxes.</summary>
    public const string LauncherTitle = "CrossoverReX Launcher";
    /// <summary>AssemblyName in MKVSDCLauncher.csproj + ".exe".</summary>
    public const string LauncherExe = "MKvsDC Launcher.exe";
    /// <summary>The game exe is told the launcher started it (it then leaves the error dialog to the launcher):
    /// src/mkvsdc_renderer_fail.cpp.</summary>
    public const string LauncherEnv = "MKVSDC_LAUNCHER";
}
