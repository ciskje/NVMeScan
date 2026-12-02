$ErrorActionPreference = "SilentlyContinue"
Write-Output ("CARTELLA: " + (Test-Path 'C:/Program Files/NVMeScan'))
$r = dotnet --list-runtimes 2>&1 | Select-String 'WindowsDesktop 8'
Write-Output ("RUNTIME-DOTNET: " + $r)
$v = (Get-ItemProperty 'HKLM:\SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App').Version
Write-Output ("RUNTIME-REG: " + $v)
$u = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' | Where-Object { $_.DisplayName -like 'NVMeScan*' } | Select-Object DisplayName, DisplayVersion
Write-Output ("UNINSTALL: " + ($u | Out-String))
