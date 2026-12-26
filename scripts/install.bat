@echo off
setlocal
rem TVToDesk Host installer launcher. The PowerShell script will request UAC elevation
rem and install to C:\Program Files\TVToDesk.
rem If UAC is unavailable, run: install.bat -PerUser
rem (installs to C:\TVToDesk for the current user, no administrator rights required).
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" %*
set "RC=%ERRORLEVEL%"
echo.
if "%RC%"=="0" (
    echo TVToDesk Host installation finished. The program is now running in the system tray.
) else (
    echo Installation did not complete ^(exit code %RC%^). See the messages above.
)
pause
exit /b %RC%
