@echo off
setlocal
if not exist "%~dp0app\SystemMarket.exe" (
  echo SystemMarket.exe is missing. Run Build.cmd or extract the complete ZIP.
  pause
  exit /b 1
)
start "" "%~dp0app\SystemMarket.exe" --tray
endlocal
