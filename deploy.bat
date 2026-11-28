@echo off
rem Double-click entry point for deploy.ps1 (ASCII only to avoid codepage issues).
setlocal
pushd "%~dp0"

echo Deploying WarotaAutoAssign.dll ...
echo.

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0deploy.ps1"
set "RC=%ERRORLEVEL%"

popd
echo.
if "%RC%"=="0" (
    echo [DONE] Deployed successfully. You can start the game now.
) else (
    echo [FAILED] Deploy failed with exit code %RC%.
    echo Close Warota.exe completely, then run this file again.
)
echo.
pause
exit /b %RC%
