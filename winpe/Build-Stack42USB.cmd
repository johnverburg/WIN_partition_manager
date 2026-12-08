@echo off
rem Double-click to build a bootable USB stick / ISO with stack42 Partition Manager (asks for admin rights).
net session >nul 2>&1
if errorlevel 1 (
  powershell -NoProfile -Command "Start-Process -Verb RunAs -FilePath \"%~f0\" -ArgumentList \"%*\""
  exit /b
)
cd /d "%~dp0"
if not "%~1"=="" goto run
echo stack42 Partition Manager - bootable USB / ISO
echo.
set "USB="
set "ISO="
set /p "USB=USB drive letter to FORMAT (e.g. E:), Enter for none: "
set /p "ISO=ISO file to write (e.g. C:\Temp\JBPartition.iso), Enter for none: "
set "ARGS="
if defined USB set "ARGS=-UsbDrive %USB%"
if defined ISO set "ARGS=%ARGS% -IsoPath "%ISO%""
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Build-Stack42USB.ps1" %ARGS%
pause
exit /b
:run
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Build-Stack42USB.ps1" %*
pause
