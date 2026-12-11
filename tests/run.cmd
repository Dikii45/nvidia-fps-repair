@echo off
setlocal
call "%~dp0..\source\build.cmd"
if errorlevel 1 exit /b 1
set "TEST_COMPILER=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%TEST_COMPILER%" set "TEST_COMPILER=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
set "TEST_DIR=%TEMP%\NvidiaFpsRepairTests-%RANDOM%-%RANDOM%"
mkdir "%TEST_DIR%" || exit /b 1
copy /y "%~dp0..\NvidiaFpsRepair.exe" "%TEST_DIR%\NvidiaFpsRepair.exe" >nul || exit /b 1
"%TEST_COMPILER%" /nologo /target:exe /reference:"%TEST_DIR%\NvidiaFpsRepair.exe" /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /out:"%TEST_DIR%\RepairTests.exe" "%~dp0RepairTests.cs"
if errorlevel 1 exit /b 1
"%TEST_DIR%\RepairTests.exe" "%TEST_DIR%" "%~dp0..\source\app.ico"
set "TEST_STATUS=%ERRORLEVEL%"
if not "%TEST_STATUS%"=="0" (
  echo Test files: "%TEST_DIR%"
  exit /b %TEST_STATUS%
)
del "%TEST_DIR%\RepairTests.exe" "%TEST_DIR%\NvidiaFpsRepair.exe" "%TEST_DIR%\test report.txt"
rmdir "%TEST_DIR%"
exit /b 0
