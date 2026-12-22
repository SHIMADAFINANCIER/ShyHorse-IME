@echo off
setlocal
pushd "%~dp0"
where pwsh.exe >nul 2>nul
if errorlevel 1 (
  powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File "%~dp0Install-Mafu.ps1" -InstallWeasel
) else (
  pwsh.exe -NoProfile -File "%~dp0Install-Mafu.ps1" -InstallWeasel
)
set "status=%errorlevel%"
popd
pause
exit /b %status%
