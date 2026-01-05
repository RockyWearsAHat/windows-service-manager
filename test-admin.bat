@echo off
echo ========================================
echo Service Manager Diagnostic Test
echo ========================================
echo.

REM Check if running as admin
net session >nul 2>&1
if %errorLevel% == 0 (
    echo [OK] Running as Administrator
) else (
    echo [ERROR] NOT running as Administrator!
    echo Please right-click this file and select "Run as administrator"
    pause
    exit /b 1
)

echo.
echo Checking .NET installation...
dotnet --version
if %errorLevel% neq 0 (
    echo [ERROR] .NET not found or not in PATH
    pause
    exit /b 1
)

echo.
echo Building application...
cd /d "%~dp0"
dotnet build -c Release
if %errorLevel% neq 0 (
    echo [ERROR] Build failed!
    pause
    exit /b 1
)

echo.
echo [OK] Build successful!
echo.
echo Testing service enumeration...
sc query type= service state= all | find /c "SERVICE_NAME:"
if %errorLevel% neq 0 (
    echo [ERROR] Cannot query services!
) else (
    echo [OK] Can query services
)

echo.
echo Checking configuration directory...
if exist "%ProgramData%\ServiceManager" (
    echo [OK] Config directory exists: %ProgramData%\ServiceManager
    dir "%ProgramData%\ServiceManager"
) else (
    echo [INFO] Config directory not yet created (will be created on first run)
)

echo.
echo ========================================
echo Diagnostic check complete!
echo ========================================
echo.
echo Now launching the application...
echo.
start "" "bin\Release\net6.0-windows\ServiceManager.exe"
echo.
echo If the application shows an error, check the details above.
echo You can also click the "Diagnostics" button in the app for more info.
echo.
pause
