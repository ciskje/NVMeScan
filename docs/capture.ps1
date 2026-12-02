Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public struct WinRect { public int Left; public int Top; public int Right; public int Bottom; }
public static class Native {
  [DllImport("shcore.dll")] public static extern int SetProcessDpiAwareness(int value);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
  [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
  [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hWnd, int dwAttribute, out WinRect pvAttribute, int cbAttribute);
}
"@
Add-Type -AssemblyName System.Drawing

$ErrorActionPreference = "Stop"
[Native]::SetProcessDpiAwareness(2) | Out-Null

$exe = Join-Path (Get-Location) "src\bin\Release\net8.0-windows\NVMeScan.exe"
if (-not (Test-Path $exe)) { throw "Exe non trovato: $exe" }

$proc = Start-Process -FilePath $exe -PassThru
try {
    $hwnd = [IntPtr]::Zero
    for ($i = 0; $i -lt 90; $i++) {
        Start-Sleep -Seconds 1
        $proc.Refresh()
        if ($proc.HasExited) { throw "Il processo e terminato (UAC negato?)." }
        if ($proc.MainWindowHandle -ne [IntPtr]::Zero -and $proc.MainWindowTitle -like "NVMeScan*") {
            $hwnd = $proc.MainWindowHandle
            break
        }
    }
    if ($hwnd -eq [IntPtr]::Zero) { throw "Finestra non apparsa entro 90 s (approva la richiesta UAC e riprova)." }

    [Native]::ShowWindow($hwnd, 9) | Out-Null
    [Native]::SetForegroundWindow($hwnd) | Out-Null
    Start-Sleep -Seconds 3

    $rc = New-Object WinRect
    $hr = [Native]::DwmGetWindowAttribute($hwnd, 9, [ref]$rc, 16)
    if ($hr -ne 0) { throw "DwmGetWindowAttribute fallito: $hr" }
    $w = $rc.Right - $rc.Left
    $h = $rc.Bottom - $rc.Top
    if ($w -lt 200 -or $h -lt 200) { throw "Rettangolo finestra non valido: ${w}x${h}" }

    $bmp = New-Object System.Drawing.Bitmap($w, $h)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $size = New-Object System.Drawing.Size($w, $h)
    $g.CopyFromScreen($rc.Left, $rc.Top, 0, 0, $size)
    $g.Dispose()

    $radius = 32
    $out = New-Object System.Drawing.Bitmap($w, $h)
    $g2 = [System.Drawing.Graphics]::FromImage($out)
    $g2.Clear([System.Drawing.Color]::Transparent)
    $g2.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc(0, 0, $radius, $radius, 180, 90)
    $path.AddArc($w - $radius, 0, $radius, $radius, 270, 90)
    $path.AddArc($w - $radius, $h - $radius, $radius, $radius, 0, 90)
    $path.AddArc(0, $h - $radius, $radius, $radius, 90, 90)
    $path.CloseFigure()
    $g2.SetClip($path)
    $g2.DrawImage($bmp, 0, 0)
    $g2.ResetClip()
    $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 42, 47, 54), 1)
    $g2.DrawPath($pen, $path)
    $g2.Dispose()
    $bmp.Dispose()

    New-Item -ItemType Directory -Force docs | Out-Null
    $dest = Join-Path (Get-Location) "docs\screenshot-dashboard.png"
    $out.Save($dest, [System.Drawing.Imaging.ImageFormat]::Png)
    $out.Dispose()
    Write-Output "OK $dest ${w}x${h}"
}
finally {
    try { if ($proc -and -not $proc.HasExited) { $proc.Kill() } } catch {}
}
