@echo off
cd /d "%~dp0"
echo Building ServiceManager...
dotnet build -c Release
if %errorlevel% == 0 (
    echo Build succeeded!
) else (
    echo Build failed!
)
pause
