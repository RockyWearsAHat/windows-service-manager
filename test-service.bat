@echo off
REM Simple test batch file that runs as a service
echo Test Service Started at %date% %time% >> "C:\ProgramData\ServiceManager\test-service.log"

:loop
echo Running... %date% %time% >> "C:\ProgramData\ServiceManager\test-service.log"
timeout /t 60 /nobreak
goto loop
