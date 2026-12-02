@echo off
setlocal
pushd "%~dp0"

:: Niente self-elevation qui: l'exe ha manifest requireAdministrator e mostra
:: un unico UAC all'avvio. (Il vecchio self-elevate causava un doppio UAC.)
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
