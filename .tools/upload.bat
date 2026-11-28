@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0upload-workshop.ps1" %*
exit /b %ERRORLEVEL%
