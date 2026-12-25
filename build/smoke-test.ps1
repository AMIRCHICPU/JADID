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
Remove-Item -Recurse -Force (Join-Path $env:TEMP 'ParvazSmoke') -ErrorAction SilentlyContinue
Start-Sleep -Seconds 9;  Shot '1-downloading-fa-dark'
Start-Sleep -Seconds 6;  Shot '2-settings-fa'
Start-Sleep -Seconds 5;  Shot '3-settings-en'
Start-Sleep -Seconds 5;  Shot '4-settings-en-light-emerald'
Start-Sleep -Seconds 5;  Shot '5-list-en-light'
Start-Sleep -Seconds 4
$alive = -not $p.HasExited
$crash = Join-Path $data 'crash.log'
if (Test-Path $crash) { Copy-Item $crash $out; Get-Content $crash | Write-Host }
$trace = Join-Path $data 'trace.log'
if (Test-Path $trace) { Copy-Item $trace $out; Write-Host '--- trace (first chance exceptions) ---'; Get-Content $trace -TotalCount 200 | Write-Host }
if ($alive) { Stop-Process -Id $p.Id -Force }

# The multi-connection download must be byte-identical to the published file.
$file = Get-ChildItem -Path (Join-Path $env:TEMP 'ParvazSmoke') -Recurse -Filter 'yt-dlp.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
if ($file) {
    $actual = (Get-FileHash $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $raw = (Invoke-WebRequest -UseBasicParsing 'https://github.com/yt-dlp/yt-dlp/releases/latest/download/SHA2-256SUMS').Content
    $sums = if ($raw -is [byte[]]) { [System.Text.Encoding]::UTF8.GetString($raw) } else { [string]$raw }
    $expected = ($sums -split "`n" | Where-Object { $_ -match '\syt-dlp\.exe\s*$' } | ForEach-Object { ($_ -split '\s+')[0] }) | Select-Object -First 1
    Write-Host "download sha256=$actual expected=$expected"
    if ($expected -and $actual -ne $expected.ToLowerInvariant()) { throw 'Downloaded file hash does not match.' }
} else {
    Write-Host 'download file not found'
}
Write-Host "alive=$alive exitcode=$(if ($p.HasExited) { $p.ExitCode })"
Get-WinEvent -LogName Application -MaxEvents 30 -ErrorAction SilentlyContinue |
    Where-Object { $_.Message -match 'ParvazDM' } | ForEach-Object { Write-Host $_.Message }
if (-not $alive -or (Test-Path $crash)) { throw 'Smoke test failed: the app did not stay running.' }
