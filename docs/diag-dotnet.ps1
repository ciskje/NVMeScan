$ErrorActionPreference = "SilentlyContinue"
Write-Output "--- sharedfx chiavi ---"
$base = 'HKLM:\SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx'
Get-ChildItem $base | ForEach-Object { Write-Output $_.PSChildName }
Write-Output "--- valore Version diretto ---"
$v = (Get-ItemProperty "$base\Microsoft.WindowsDesktop.App").Version
Write-Output ("Version=[{0}]" -f $v)
Write-Output "--- sottachiavi WindowsDesktop.App ---"
Get-ChildItem "$base\Microsoft.WindowsDesktop.App" | ForEach-Object { Write-Output $_.PSChildName }
Write-Output "--- cartelle runtime su disco ---"
$d = 'C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App'
if (Test-Path $d) { Get-ChildItem $d | ForEach-Object { Write-Output $_.Name } } else { Write-Output "(cartella assente)" }
Write-Output "--- dotnet dir ---"
if (Test-Path 'C:\Program Files\dotnet\dotnet.exe') { Write-Output "dotnet.exe presente" } else { Write-Output "dotnet.exe assente" }
