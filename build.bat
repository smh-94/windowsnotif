@echo off
rem Builds ToastCorner.exe with the C# compiler included in Windows, then starts it.
rem Use "build.bat nostart" to build only.
cd /d "%~dp0"
set "FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
"%FW%\csc.exe" /nologo /target:winexe /out:ToastCorner.exe /win32icon:ToastCorner.ico /resource:ToastCorner.ico /r:System.Windows.Forms.dll /r:System.Drawing.dll /lib:"%FW%\WPF" /r:WindowsBase.dll /r:UIAutomationClient.dll /r:UIAutomationTypes.dll /r:System.Web.Extensions.dll ToastCorner.cs Updater.cs
if errorlevel 1 (
  echo Build failed. If ToastCorner is already running, exit it from the tray first.
  pause
  exit /b 1
)
if not "%1"=="nostart" start "" ToastCorner.exe
