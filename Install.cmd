@echo off
setlocal
pushd "%~dp0"
powershell.exe -NoProfile -File ".\scripts\Install.ps1"
set "rc=%errorlevel%"
if not "%rc%"=="0" echo See docs\INSTALL.md for setup help.
popd
pause
exit /b %rc%
