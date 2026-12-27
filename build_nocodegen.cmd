@echo off
rem Configure + build without re-running codegen (generated\ unchanged). Args as build.bat (native / nonative).
call "%~dp0env.bat"
cd /d "%~dp0"
set "SDK=C:\rexglue-sdk\out\install\win-amd64"
set "NATIVE_ARG="
if /i "%~1"=="native" set "NATIVE_ARG=-DMKVSDC_NATIVE_RENDERER=ON -DMKVSDC_NATIVE_HOOKS=ON"
if /i "%~1"=="nonative" set "NATIVE_ARG=-DMKVSDC_NATIVE_RENDERER=OFF"
cmake --preset win-amd64-relwithdebinfo -DCMAKE_PREFIX_PATH="%SDK%" -Drexglue_DIR="%SDK%\lib\cmake\rexglue" -DCMAKE_CXX_FLAGS_RELWITHDEBINFO="-O2 -DNDEBUG" %NATIVE_ARG% || exit /b 1
cmake --build --preset win-amd64-relwithdebinfo || exit /b 1
set "OUT=out\build\win-amd64-relwithdebinfo"
for %%f in (rexruntimerd.dll rexgpu-xenosrd.dll TracyClientrd.dll) do copy /y "%SDK%\bin\%%f" "%OUT%\" >nul
echo Built: %CD%\%OUT%\mkvsdc.exe
