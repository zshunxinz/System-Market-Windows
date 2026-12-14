@echo off
setlocal
pushd "%~dp0" || exit /b 1
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo Required Windows component: .NET Framework 4.8.
  pause
  popd
  exit /b 1
)
if not exist "app" mkdir "app"
"%CSC%" /nologo /warnaserror+ /utf8output /codepage:65001 /optimize+ /target:winexe /platform:anycpu /win32manifest:src\app.manifest /win32icon:app\SystemMarket.ico /reference:System.dll,System.Core.dll,System.Drawing.dll,System.Windows.Forms.dll /out:app\SystemMarket.exe src\*.cs
set "RC=%ERRORLEVEL%"
if "%RC%"=="0" echo Built app\SystemMarket.exe
if not "%RC%"=="0" echo Close System Market from the tray before rebuilding.
pause
popd
exit /b %RC%
