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
if not exist "bin" mkdir "bin"
"%CSC%" /nologo /warnaserror+ /utf8output /codepage:65001 /target:exe /main:SystemMarket.CoreTests /reference:System.Core.dll,System.Drawing.dll /out:bin\SystemMarket.CoreTests.exe src\MarketCore.cs src\MarketSeries.cs src\Incidents.cs src\ResourceWatch.cs src\WatchPersistence.cs src\WatchDashboard.cs src\Temperatures.cs src\TemperatureTrend.cs src\WindowsTemperature.cs src\Native.cs src\Appearance.cs src\WindowsSampler.cs src\WatchSegments.cs src\GraphicsResources.cs src\AppNetwork.cs tests\*.cs
if errorlevel 1 (pause & popd & exit /b 1)
bin\SystemMarket.CoreTests.exe
set "RC=%ERRORLEVEL%"
pause
popd
exit /b %RC%
