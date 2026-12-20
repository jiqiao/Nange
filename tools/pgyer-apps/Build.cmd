@echo off
rem Compile the window version of pgyer-apps with the built-in .NET Framework 4.8 compiler.
rem No .NET SDK / NuGet needed - only what ships with Windows 10/11.
setlocal
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    echo [ERROR] csc.exe not found. .NET Framework 4.x is required.
    exit /b 1
)
"%CSC%" /nologo /target:winexe /platform:anycpu /codepage:65001 /optimize+ ^
  /out:"%~dp0pgyer-apps.exe" ^
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  "%~dp0PgyerAppInfo.cs"
if errorlevel 1 (
    echo [ERROR] build failed.
    exit /b 1
)
echo [OK] built: %~dp0pgyer-apps.exe
