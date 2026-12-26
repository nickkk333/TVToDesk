@echo off
setlocal
rem TVToDesk Host uninstaller launcher. The PowerShell script will request UAC elevation
rem when the program is installed in C:\Program Files\TVToDesk.
rem A per-user install in C:\TVToDesk is removed without administrator rights.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0uninstall.ps1" %*
set "RC=%ERRORLEVEL%"
echo.
if "%RC%"=="0" (
    echo TVToDesk Host uninstall finished.
) else (
    echo Uninstall did not complete ^(exit code %RC%^). See the messages above.
)
pause
exit /b %RC%
