<#
.SYNOPSIS
  Starts Veyra, waits, screenshots the desktop and reports whether it stayed up. On a crash it prints the
  app log and the Windows Application event log entries for Veyra.exe.
#>
param([Parameter(Mandatory)][string]$AppDir, [Parameter(Mandatory)][string]$OutDir)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$exe = Join-Path (Resolve-Path $AppDir) 'Veyra.exe'
$started = Get-Date
$p = Start-Process -FilePath $exe -PassThru -WorkingDirectory (Split-Path $exe)
Start-Sleep -Seconds 25

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$bmp = New-Object System.Drawing.Bitmap $bounds.Width, $bounds.Height
[System.Drawing.Graphics]::FromImage($bmp).CopyFromScreen($bounds.Location, [System.Drawing.Point]::Empty, $bounds.Size)
$bmp.Save((Join-Path $OutDir 'desktop.png'), [System.Drawing.Imaging.ImageFormat]::Png)
# A small JPEG copy, base64 in the log, so the screenshot can be read without downloading artifacts.
$small = New-Object System.Drawing.Bitmap $bmp, ([int]($bounds.Width * 0.6)), ([int]($bounds.Height * 0.6))
$ms = New-Object System.IO.MemoryStream
$codec = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object MimeType -eq 'image/jpeg'
$params = New-Object System.Drawing.Imaging.EncoderParameters 1
$params.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality), 70L
$small.Save($ms, $codec, $params)
"SCREENSHOT-BEGIN"; [Convert]::ToBase64String($ms.ToArray()) -split '(.{1000})' | Where-Object { $_ }; "SCREENSHOT-END"

$log = Join-Path $env:LOCALAPPDATA 'Veyra\Logs\veyra.log'
if (Test-Path $log) { Copy-Item $log $OutDir; "---- veyra.log ----"; Get-Content $log }

$alive = -not $p.HasExited
"Process alive after 25 s: $alive"
if ($alive) {
  $p.Refresh(); "Main window title: '$($p.MainWindowTitle)'  handle: $($p.MainWindowHandle)"
  Stop-Process -Id $p.Id -Force
} else {
  "Exit code: $($p.ExitCode)"
}
"---- Application event log ----"
Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $started } -ErrorAction SilentlyContinue |
  Where-Object { $_.Message -match 'Veyra' -or $_.ProviderName -in '.NET Runtime', 'Application Error', 'Windows Error Reporting' } |
  ForEach-Object { "[$($_.ProviderName)] $($_.Message)" } | Tee-Object -FilePath (Join-Path $OutDir 'events.txt')
if (-not $alive) { throw "Veyra exited during start-up." }
if ((Test-Path $log) -and (Select-String -Path $log -Pattern 'FATAL|Unhandled' -Quiet)) { throw "Veyra reported an error during start-up (see veyra.log above)." }

# ---- Player close smoke test ----
# Every crash so far happened while closing the player (natively, so the process just vanished). Veyra drives
# its real windows through those paths itself with --smoke-player and must then exit cleanly on its own.
"---- Player close smoke test ----"
if (Test-Path $log) { Remove-Item $log }
$started = Get-Date
$p = Start-Process -FilePath $exe -ArgumentList '--smoke-player' -PassThru -WorkingDirectory (Split-Path $exe)
$null = $p.Handle  # Without touching the handle first, PowerShell can't report the exit code later.
$exited = $p.WaitForExit(90000)
if (-not $exited) { Stop-Process -Id $p.Id -Force }
if (Test-Path $log) { Copy-Item $log (Join-Path $OutDir 'veyra-smoke-player.log'); "---- veyra.log ----"; Get-Content $log }
$events = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $started } -ErrorAction SilentlyContinue |
  Where-Object { $_.Message -match 'Veyra' -or $_.ProviderName -in '.NET Runtime', 'Application Error', 'Windows Error Reporting' }
$events | ForEach-Object { "[$($_.ProviderName)] $($_.Message)" } | Tee-Object -FilePath (Join-Path $OutDir 'events-smoke-player.txt')
if (-not $exited) { throw "Veyra didn't exit within 90 s of the player close smoke test." }
"Exit code: $($p.ExitCode)"
if ($p.ExitCode -ne 0) { throw ("Veyra crashed during the player close smoke test (exit code 0x{0:X8})." -f $p.ExitCode) }
if (-not (Test-Path $log) -or -not (Select-String -Path $log -Pattern 'Smoke: closing the app with the player open' -SimpleMatch -Quiet)) {
  throw "The player close smoke test didn't run to the end (see veyra.log above)."
}
if (Select-String -Path $log -Pattern 'FATAL|Unhandled|Unobserved' -Quiet) { throw "Veyra reported an error during the player close smoke test (see veyra.log above)." }
if ($events | Where-Object { $_.ProviderName -in 'Application Error', '.NET Runtime' -and $_.Message -match 'Veyra' }) {
  throw "Windows recorded a Veyra crash during the player close smoke test (see the events above)."
}
"Player close smoke test passed."
