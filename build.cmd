@echo off
rem Builds HpBatteryStandalone.exe with the compiler that ships with .NET Framework.
rem No SDK, no NuGet, no project file required.
setlocal
set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" (
    echo csc.exe not found at %CSC%
    exit /b 1
)
if not exist bin mkdir bin
"%CSC%" /nologo /target:winexe /platform:x64 /out:bin\HpBatteryStandalone.exe ^
    /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
    /r:System.Xml.dll /r:System.Management.dll ^
    src\BatteryNative.cs src\BatteryData.cs src\CaslCellReader.cs ^
    src\HpWmiBattery.cs src\CellChart.cs src\PackChart.cs src\MainForm.cs
if errorlevel 1 exit /b 1
echo Built bin\HpBatteryStandalone.exe
