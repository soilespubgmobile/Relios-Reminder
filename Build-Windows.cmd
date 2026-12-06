@echo off
cd /d "%~dp0"
powershell.exe -NoProfile -File "%~dp0Build-Windows.ps1"
if errorlevel 1 echo Build failed. Review the messages above.
pause
