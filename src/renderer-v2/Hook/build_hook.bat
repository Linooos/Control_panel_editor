@echo off
setlocal
set "ARCH=%~1"
if "%ARCH%"=="" set "ARCH=x64"

if /I "%ARCH%"=="arm64" (
    set "VSCMD_ARCH=arm64"
    set "OUT_SUB=arm64"
) else (
    set "VSCMD_ARCH=amd64"
    set "OUT_SUB=x64"
)

set "VSDEV=C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\Common7\Tools\VsDevCmd.bat"
if defined WCB_VSDEV set "VSDEV=%WCB_VSDEV%"
if not exist "%VSDEV%" if exist "C:\BuildTools\Common7\Tools\VsDevCmd.bat" set "VSDEV=C:\BuildTools\Common7\Tools\VsDevCmd.bat"
call "%VSDEV%" -arch=%VSCMD_ARCH% -host_arch=amd64 >nul
if errorlevel 1 exit /b 1

set "SRC_DIR=%~dp0"
for %%I in ("%~dp0..\..\..") do set "ROOT=%%~fI"
set "V2_DIR=%~dp0.."
set "OUT_DIR=%ROOT%\dist\wincontrolbar-hook-v2"
set "OBJ_DIR=%ROOT%\build\hook-v2\%OUT_SUB%"
if not exist "%OBJ_DIR%" mkdir "%OBJ_DIR%"
if not exist "%OUT_DIR%" mkdir "%OUT_DIR%"

pushd "%SRC_DIR%"
echo === Building WinControlBar.Hook.dll v2 (renderer-v2 / proto2, %OUT_SUB%, UTF-8) ===
cl /nologo /std:c++20 /utf-8 /EHsc /O2 /LD /MD /DUNICODE /D_UNICODE ^
    /I"%V2_DIR%" /I"%SRC_DIR%." ^
    /Fo"%OBJ_DIR%\\" ^
    config.cpp hook_tap.cpp ^
    "%V2_DIR%\deck_catalog_v2.cpp" ^
    "%V2_DIR%\deck_snapshot_v2.cpp" ^
    "%V2_DIR%\deck_layout_v2.cpp" ^
    "%V2_DIR%\deck_bridge_v2.cpp" ^
    "%V2_DIR%\deck_outbox_v2.cpp" ^
    "%SRC_DIR%\deck_control_v4.cpp" ^
    "%SRC_DIR%\deck_snapshot_v4.cpp" ^
    "%SRC_DIR%\deck_v4_model.cpp" ^
    "%SRC_DIR%\deck_v4_poll.cpp" ^
    "%SRC_DIR%\deck_v4_renderer.cpp" ^
    "%SRC_DIR%\deck_primitives_v4.cpp" ^
    /link /DEF:WinControlBar.Hook.def ^
    /OUT:"%OUT_DIR%\WinControlBar.Hook.dll" ^
    /IMPLIB:"%OUT_DIR%\WinControlBar.Hook.lib" ^
    ws2_32.lib winhttp.lib shell32.lib ole32.lib
set ERR=%ERRORLEVEL%
popd
if %ERR% neq 0 exit /b %ERR%
echo === Built %OUT_DIR%\WinControlBar.Hook.dll (v2) ===
