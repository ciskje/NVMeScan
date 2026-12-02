$ErrorActionPreference = "Stop"
$p = Start-Process -FilePath 'C:/Temp/opencode/NVMeScan-Setup.exe' -ArgumentList '/VERYSILENT' -PassThru
for ($i = 0; $i -lt 24; $i++) {
    Start-Sleep -Seconds 5
    $r = Get-Process -Id $p.Id -ErrorAction SilentlyContinue
    if (-not $r) { break }
}
if (Test-Path 'C:/Program Files/NVMeScan/NVMeScan.exe') {
    $v = (Get-Item 'C:/Program Files/NVMeScan/NVMeScan.exe').VersionInfo.FileVersion
    Write-Output "INSTALL-OK versione $v"
} else {
    Write-Output "INSTALL-KO"
    exit 1
}
