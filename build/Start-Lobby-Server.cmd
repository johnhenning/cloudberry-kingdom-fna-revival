@echo off
setlocal
pushd "%~dp0" || exit /b 1
LobbyServer\CloudberryKingdom.LobbyServer.exe --urls http://127.0.0.1:5050
set "LOBBY_EXIT=%ERRORLEVEL%"
popd
if not "%LOBBY_EXIT%"=="0" pause
exit /b %LOBBY_EXIT%
