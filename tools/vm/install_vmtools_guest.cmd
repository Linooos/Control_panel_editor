@echo off
set LOG=C:\WCB\logs\vmtools-install.log
echo [%DATE% %TIME%] start > "%LOG%"
powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "Expand-Archive -LiteralPath 'C:\WCB\vmtools-package.zip' -DestinationPath 'C:\WCB\vmtooldist' -Force" >> "%LOG%" 2>&1
if errorlevel 1 (echo extract failed >> "%LOG%" & exit /b 1)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "C:\WCB\vmtooldist\vmtools\install.ps1" -AdvertiseHost 192.168.224.130 >> "%LOG%" 2>&1
echo [%DATE% %TIME%] install exit=%ERRORLEVEL% >> "%LOG%"
exit /b 0
