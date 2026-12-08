@echo off
setlocal
pushd "%~dp0" || exit /b 1

for %%F in (CloudberryKingdom.exe CloudberryKingdom.dll hostfxr.dll SDL3.dll FNA3D.dll Content\White.xnb) do (
    if not exist "%%F" (
        echo Missing %%F. Build the desktop preview before using this launcher.
        pause
        popd
        exit /b 1
    )
)

set "FNA_PLATFORM_BACKEND=SDL3"
set "FNA3D_FORCE_DRIVER=D3D11"
set "FNA3D_D3D11_USE_WARP=0"
set "CLOUDBERRY_STARTUP_DIAGNOSTICS=1"
set "DOTNET_HOST_TRACE=1"
set "DOTNET_HOST_TRACE_VERBOSITY=2"
set "DOTNET_HOST_TRACEFILE=%TEMP%\CloudberryKingdom-host-%RANDOM%.txt"
set "STARTUP_LOG=%TEMP%\CloudberryKingdom-startup-%RANDOM%.txt"

set "WINDOW_MODE=--safe-window"
set "WINDOW_MODE_LABEL=windowed"
if /i "%~1"=="--fullscreen" (
    set "WINDOW_MODE=--fullscreen"
    set "WINDOW_MODE_LABEL=fullscreen"
)
echo Starting Cloudberry Kingdom in %WINDOW_MODE_LABEL% mode with Direct3D 11.
"%~dp0CloudberryKingdom.exe" %WINDOW_MODE% >"%STARTUP_LOG%" 2>&1
set "GAME_EXIT=%ERRORLEVEL%"
>>"%STARTUP_LOG%" echo Exit code: %GAME_EXIT%

if not "%GAME_EXIT%"=="0" (
    echo.
    type "%STARTUP_LOG%"
)
echo.
echo Cloudberry Kingdom exited with code %GAME_EXIT%.
echo Startup log: "%STARTUP_LOG%"
echo .NET host trace: "%DOTNET_HOST_TRACEFILE%"
pause
popd
exit /b %GAME_EXIT%
