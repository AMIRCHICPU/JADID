<#
  Launches the published app, checks it stays up and writes no crash log, and saves screenshots
  in Persian and English. Used by CI; also handy locally after build-installer.ps1.
#>
param([string] $Exe = (Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\publish\win-x64\ParvazDM.exe'))
$ErrorActionPreference = 'Stop'
$out = Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts\smoke'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$data = Join-Path $env:LOCALAPPDATA 'ParvazDM'
Remove-Item -Recurse -Force $data -ErrorAction SilentlyContinue

Add-Type -AssemblyName System.Drawing, System.Windows.Forms
function Shot($name) {
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
    $bmp.Save((Join-Path $out "$name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
}

$env:PARVAZ_TRACE = '1'
$env:PARVAZ_SMOKE = '1'
$p = Start-Process -FilePath $Exe -PassThru
# The app walks through its states on a timer (see App.RunSmokeAsync); capture each one.
Start-Sleep -Seconds 7;  Shot '1-list-fa-dark'
Start-Sleep -Seconds 5;  Shot '2-settings-fa'
Start-Sleep -Seconds 5;  Shot '3-settings-en'
Start-Sleep -Seconds 5;  Shot '4-settings-en-light-emerald'
Start-Sleep -Seconds 5;  Shot '5-list-en-light'
$alive = -not $p.HasExited
$crash = Join-Path $data 'crash.log'
if (Test-Path $crash) { Copy-Item $crash $out; Get-Content $crash | Write-Host }
$trace = Join-Path $data 'trace.log'
if (Test-Path $trace) { Copy-Item $trace $out; Write-Host '--- trace (first chance exceptions) ---'; Get-Content $trace -TotalCount 200 | Write-Host }
if ($alive) { Stop-Process -Id $p.Id -Force }
Write-Host "alive=$alive exitcode=$(if ($p.HasExited) { $p.ExitCode })"
Get-WinEvent -LogName Application -MaxEvents 30 -ErrorAction SilentlyContinue |
    Where-Object { $_.Message -match 'ParvazDM' } | ForEach-Object { Write-Host $_.Message }
if (-not $alive -or (Test-Path $crash)) { throw 'Smoke test failed: the app did not stay running.' }
