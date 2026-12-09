@echo off
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File "%~dp0Tools\Start-SteamServer.ps1" %*
set "launcherExit=%ERRORLEVEL%"
if not "%launcherExit%" == "0" pause
exit /b %launcherExit%
