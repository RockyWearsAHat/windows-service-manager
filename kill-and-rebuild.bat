@echo off
echo Stopping all processes...
taskkill /F /IM ServiceManager.exe >nul 2>&1
taskkill /F /IM dotnet.exe >nul 2>&1
timeout /t 2 /nobreak >nul

echo.
echo Building main application...
cd /d "c:\Users\Alex\Desktop\Service Manager"
dotnet build -c Release

echo.
echo Building webhook service...
cd /d "c:\Users\Alex\Desktop\Service Manager\WebhookService"
dotnet build -c Release

echo.
echo Done! Press any key to exit...
pause >nul
