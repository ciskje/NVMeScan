@echo off
setlocal
pushd "%~dp0"

:: Self-elevate: raw LBA read richiede Admin (manifest requireAdministrator)
net session >nul 2>&1
if %errorlevel% neq 0 (
    echo [NVMeScan] Richiesta privilegi Amministratore...
    powershell -NoProfile -Command "Start-Process '%~f0' -Verb runas"
    popd
    exit /b 0
)

echo [NVMeScan] Compilazione versione Debug...
dotnet build "src\NVMeScan.csproj" -c Debug
if errorlevel 1 (
    echo [ERRORE] Compilazione Debug fallita.
    pause
    popd
    exit /b 1
)

echo [NVMeScan] Avvio NVMeScan (Debug)...
"src\bin\Debug\net8.0-windows\NVMeScan.exe" %*
set EXITCODE=%ERRORLEVEL%

popd
exit /b %EXITCODE%
