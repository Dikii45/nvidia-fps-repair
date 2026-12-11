@echo off
setlocal
set "REPAIR_COMPILER=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%REPAIR_COMPILER%" set "REPAIR_COMPILER=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
"%REPAIR_COMPILER%" /nologo /target:winexe /platform:anycpu /optimize+ /win32icon:"%~dp0app.ico" /resource:"%~dp0app.ico",NvidiaFpsRepair.app.ico /win32manifest:"%~dp0app.manifest" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.ServiceProcess.dll /out:"%~dp0..\NvidiaFpsRepair.exe" "%~dp0NvidiaFpsRepair.cs"
exit /b %errorlevel%
