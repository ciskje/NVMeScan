@echo off
rem NVMeScan setup builder: framework-dependent publish + Inno Setup installer.
rem Reads the current version from src\version.txt (X.Y.build) and injects it
rem into the installer (AppVersion + AppVersion4 x.y.z.w) via ISCC /D defines.
setlocal
pushd "%~dp0"

echo [NVMeScan] Pubblicazione payload framework-dependent...
dotnet publish "src\NVMeScan.csproj" -c Release -o "publish\app"
if errorlevel 1 (
    echo [ERRORE] Publish fallita.
    popd
    exit /b 1
)

for /f "usebackq delims=" %%v in ("src\version.txt") do set "VER=%%v"
echo [NVMeScan] Versione installer: %VER% (%VER%.0)

set "ISCC=%LOCALAPPDATA%\Programs\Inno Setup 7\ISCC.exe"
if not exist "%ISCC%" set "ISCC=%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" set "ISCC=C:\Program Files\Inno Setup 7\ISCC.exe"
if not exist "%ISCC%" set "ISCC=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" set "ISCC=%ProgramFiles%\Inno Setup 6\ISCC.exe"
if not exist "%ISCC%" (
    echo Inno Setup 6/7 non trovato. Installalo da https://jrsoftware.org/isdl.php e riprova.
    popd
    exit /b 1
)

pushd installer
"%ISCC%" /DAppVersion=%VER% /DAppVersion4=%VER%.0 NVMeScan.iss
if errorlevel 1 (
    echo [ERRORE] Compilazione installer fallita.
    popd
    popd
    exit /b 1
)
popd

echo.
echo [OK] Installer pronto: %~dp0installer\NVMeScan-Setup.exe
copy /y "%~dp0installer\NVMeScan-Setup.exe" "%~dp0installer\NVMeScan-Setup-%VER%.exe" >nul
echo [OK] Copia versionata: %~dp0installer\NVMeScan-Setup-%VER%.exe
popd
exit /b 0
