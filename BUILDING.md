# Building

Needs Visual Studio 2022 Build Tools, LLVM (clang), CMake, Ninja, Python 3 and the .NET 8 SDK.

1. Put the extracted disc files, with title update 1 applied, in `assets\` and the title update's data files in `update\`
   (the launcher's Setup does both).
2. Build the ReXGlue SDK v0.10 and set its path at the top of `build.bat`.
3. `python -I tools/nr_fetch_third_party.py` fetches plume and XenosRecomp at pinned commits and applies `patches\`.
4. `build.bat native` runs the code generation for `default.xex` into `generated\`, then configures and builds `mkvsdc.exe`.
5. `dotnet publish launcher -c Release -o launcher\publish` builds the launcher.
6. `tools\release.ps1` makes the release zip.

`generated\` is made from your own `default.xex` and must not be published.
