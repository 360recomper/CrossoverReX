# Builds the public download (GitHub Releases), ported from UFC's tools\release.ps1:
#   <OutDir>\MKvsDC-Recomp-<Version>.zip   launcher + game, no game files
#   tools\release.ps1 [-Version v0.2.0] [-GameBuild <dir with mkvsdc.exe>] [-OutDir <folder>]
# The zip name must match the launcher updater's pattern (launcher\Updater.cs: MKvsDC-Recomp-*.zip), and the tag must
# be a version (v0.2.0) for the update check to compare it.
# Inside one MKvsDC-Recomp-<Version>\ folder: MKvsDC Launcher.exe, mkvsdc.exe (native renderer included), SDK DLLs + app-local VC++ runtime, the shader cache tools the launcher runs on the player's disc files
# (mkvsdc_shader_extract.exe, XenosRecomp.exe, mkvsdc_prelink.exe, dxcompiler.dll, dxil.dll), README.txt,
# LICENSE.txt, CREDITS.md, empty mods\. No game files, PDB, assets, saves, shader caches or logs.
# The only build is RelWithDebInfo (build.bat native), so its rd/Tracy DLLs ship, as in native-test1.
param(
  [string]$Version = 'v0.1.0',
  [string]$GameBuild,
  [string]$Date = (Get-Date -Format 'yyyy-MM-dd'),
  [string]$OutDir = "$PSScriptRoot\..\release-out"
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $GameBuild) { $GameBuild = "$root\out\build\win-amd64-relwithdebinfo" }
if (-not (Test-Path "$GameBuild\mkvsdc.exe")) { throw "no mkvsdc.exe in $GameBuild : run build.bat native" }
$launcher = "$root\launcher\publish\MKvsDC Launcher.exe"
if (-not (Test-Path $launcher)) { throw "no launcher: dotnet publish launcher -c Release -o launcher\publish" }

# The launcher's version must match the tag, or the update check offers this same release again.
$lv = (Get-Item $launcher).VersionInfo.ProductVersion -replace '\+.*$', ''
if ("v$lv" -ne $Version) { throw "launcher is $lv but the tag is $Version : set AppVersion.Launcher / csproj Version and republish" }

$name = "MKvsDC-Recomp-$Version"
$stageRoot = Join-Path $OutDir "_release_stage"
$stage = Join-Path $stageRoot $name
$zip = Join-Path $OutDir "$name.zip"
New-Item -ItemType Directory -Force $OutDir | Out-Null
if (Test-Path $stageRoot) { Remove-Item -Recurse -Force $stageRoot }
if (Test-Path $zip) { Remove-Item -Force $zip }
New-Item -ItemType Directory -Force $stage, "$stage\mods" | Out-Null

Copy-Item $launcher $stage
Copy-Item "$GameBuild\mkvsdc.exe" $stage
Get-ChildItem $GameBuild -Filter *.dll | ForEach-Object { Copy-Item $_.FullName $stage }

# Native-only for players (launcher\NativeRenderer.cs): the renderer is in the exe and needs the cache tools.
$dllText = [Text.Encoding]::GetEncoding(28591).GetString([IO.File]::ReadAllBytes("$stage\mkvsdc.exe"))
if (-not $dllText.Contains('mkvsdc_native_scale')) { throw "mkvsdc.exe has no native renderer: build.bat native" }
Remove-Variable dllText
if (-not (Get-ChildItem $stage -Filter 'rexgpu-xenos*.dll')) { throw "no rexgpu-xenos*.dll: the native renderer loads its null backend" }
foreach ($f in 'mkvsdc_shader_extract.exe', 'XenosRecomp.exe', 'mkvsdc_prelink.exe', 'dxcompiler.dll', 'dxil.dll') {
  if (-not (Test-Path "$GameBuild\$f")) { throw "no $f in $GameBuild : build.bat native" }
  Copy-Item "$GameBuild\$f" $stage -Force
}
$seed = "$root\config\native\pipelines_seed.bin"
if (Test-Path $seed) { Copy-Item $seed $stage -Force }   # optional: fewer first-time hitches

# App-local VC++ runtime so players need no redistributable installer.
$crt = Get-ChildItem 'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Redist\MSVC\*\x64\Microsoft.VC143.CRT' -ErrorAction SilentlyContinue |
  Sort-Object Name -Descending | Select-Object -First 1
if ($crt) {
  foreach ($d in 'msvcp140.dll', 'msvcp140_atomic_wait.dll', 'vcruntime140.dll', 'vcruntime140_1.dll') {
    Copy-Item (Join-Path $crt.FullName $d) $stage
  }
} else { Write-Warning 'VC++ redist folder not found: CRT DLLs not bundled' }

# Every DLL a shipped program needs must be in the folder or part of Windows. XenosRecomp.exe once needed an fmt.dll
# that only this PC had: Windows shows a box nobody sees and the launcher's shader step never ends (2026-12-25).
function Get-Imports([string]$File) {
  $s = [IO.File]::OpenRead($File); $pe = [Reflection.PortableExecutable.PEReader]::new($s)
  try {
    $rva = $pe.PEHeaders.PEHeader.ImportTableDirectory.RelativeVirtualAddress
    if ($rva -eq 0) { return }
    $b = $pe.GetSectionData($rva).GetReader()
    while ($b.RemainingBytes -ge 20) {
      $first = $b.ReadInt32(); $null = $b.ReadInt32(); $null = $b.ReadInt32(); $name = $b.ReadInt32(); $null = $b.ReadInt32()
      if ($name -eq 0) { break }
      $r = $pe.GetSectionData($name).GetReader(); $t = ''
      while (($c = $r.ReadByte()) -ne 0) { $t += [char]$c }
      $t
    }
  } finally { $pe.Dispose(); $s.Dispose() }
}
$inWindows = '^(api-ms-win-|ext-ms-)|^(kernel32|user32|gdi32|advapi32|shell32|ole32|oleaut32|ntdll|ws2_32|winmm|version|setupapi|cfgmgr32|imm32|dxgi|d3d11|d3d12|dwmapi|dbghelp|bcrypt|crypt32|iphlpapi|shlwapi|uxtheme|comctl32|comdlg32|hid|mmdevapi|avrt|propsys|rpcrt4|secur32|ucrtbase|msvcrt|dinput8|xinput1_4|userenv|psapi|powrprof|d3dcompiler_47)\.dll$'
$missing = foreach ($f in Get-ChildItem $stage -File | Where-Object { $_.Extension -in '.exe', '.dll' }) {
  foreach ($d in Get-Imports $f.FullName) {
    if ($d -notmatch $inWindows -and -not (Test-Path "$stage\$d")) { "$($f.Name) needs $d" }
  }
}
if ($missing) { throw "not in the package and not part of Windows: $($missing -join '; ')" }

# No mkvsdc.toml in the zip (v0.2.0+): unzipping a release over an old folder must not reset settings or move saves.
# The launcher adds the missing keys when it starts (launcher\Defaults.cs: the scale on a new install, mods_root, and
# user_data_root = the game files if native-test1 saves are there, else userdata).

Copy-Item "$PSScriptRoot\release\README.txt" "$stage\README.txt"
Copy-Item "$root\LICENSE" "$stage\LICENSE.txt"
Copy-Item "$root\CREDITS.md" "$stage\CREDITS.md"
Copy-Item "$root\launcher\Fonts\*-OFL.txt" $stage   # the launcher's font: its licence goes along

Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
Get-ChildItem -Recurse $stage | Where-Object { -not $_.PSIsContainer } |
  Select-Object @{n = 'File'; e = { $_.FullName.Substring($stage.Length + 1) } }, Length | Format-Table -AutoSize
Remove-Item -Recurse -Force $stageRoot

"GameBuild: $GameBuild"
"ZIP:   $zip  ($([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB)  sha256 $((Get-FileHash -Algorithm SHA256 $zip).Hash.ToLower())"
