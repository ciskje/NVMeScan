@echo off
setlocal
pushd "%~dp0"

echo [NVMeScan] Pubblicazione versione Release (win-x64)...
dotnet publish "src\NVMeScan.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=None -o "publish"
if errorlevel 1 (
    echo [ERRORE] Pubblicazione Release fallita.
    pause
    popd
    exit /b 1
)

echo.
echo [OK] Release pubblicata in: %~dp0publish\NVMeScan.exe
popd
exit /b 0
