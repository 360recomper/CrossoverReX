@echo off
rem Codegen + configure + build this game against the EA MMA ReXGlue SDK copy
rem (C:\rexglue-sdk, branch eamma = the UFC3 nightly + FNC Reborn's SDK fixes;
rem read only from here - build it there with its build-eamma-sdk.bat).
call "%~dp0env.bat"
cd /d "%~dp0"
set "SDK=C:\rexglue-sdk\out\install\win-amd64"
if not exist assets\default.xex (
  echo assets\default.xex missing - assets\ is your extracted disc files
  exit /b 1
)
rem build.bat native / nonative (kept in the CMake cache): native = the native renderer in mkvsdc.exe
rem (the default renderer then; needs the shader cache: python -I tools\nr_build_shader_cache.py).
set "NATIVE_ARG="
if /i "%~1"=="native" set "NATIVE_ARG=-DMKVSDC_NATIVE_RENDERER=ON -DMKVSDC_NATIVE_HOOKS=ON"
if /i "%~1"=="nonative" set "NATIVE_ARG=-DMKVSDC_NATIVE_RENDERER=OFF"
"%SDK%\bin\rexglue.exe" codegen mkvsdc_manifest.toml || exit /b 1
cmake --preset win-amd64-relwithdebinfo -DCMAKE_PREFIX_PATH="%SDK%" -Drexglue_DIR="%SDK%\lib\cmake\rexglue" -DCMAKE_CXX_FLAGS_RELWITHDEBINFO="-O2 -DNDEBUG" %NATIVE_ARG% || exit /b 1
cmake --build --preset win-amd64-relwithdebinfo || exit /b 1
set "OUT=out\build\win-amd64-relwithdebinfo"
for %%f in (rexruntimerd.dll rexgpu-xenosrd.dll TracyClientrd.dll) do (
  copy /y "%SDK%\bin\%%f" "%OUT%\" >nul || exit /b 1
)
echo.
echo Built: %CD%\%OUT%\mkvsdc.exe
