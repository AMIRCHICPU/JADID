<#
.SYNOPSIS
  Builds, tests and packages Parvaz Download Manager into a Windows installer.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File build\build-installer.ps1
  powershell -ExecutionPolicy Bypass -File build\build-installer.ps1 -Arch arm64 -SkipTests

  Output: artifacts\installer\ParvazDM-Setup-<version>-<arch>.exe
  Needs: .NET 10 SDK and Inno Setup 6 (installed automatically with winget or Chocolatey if missing).
#>
[CmdletBinding()]
param(
    [ValidateSet('x64', 'arm64')] [string] $Arch = 'x64',
    [string] $Configuration = 'Release',
    [string] $Version = '1.0.0',
    [switch] $SkipTests
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path -Parent $PSScriptRoot
$rid = "win-$Arch"
$publish = Join-Path $root "artifacts\publish\$rid"
$tools = Join-Path $publish 'tools'
$cache = Join-Path $root 'artifacts\cache'
New-Item -ItemType Directory -Force -Path $cache | Out-Null

function Step($text) { Write-Host "`n==> $text" -ForegroundColor Cyan }

Step 'Checking .NET SDK'
$sdk = (& dotnet --version)
if (-not $sdk.StartsWith('10.')) { throw ".NET 10 SDK is required (found $sdk). Install it from https://dotnet.microsoft.com/download/dotnet/10.0" }

if (-not $SkipTests) {
    Step 'Running tests'
    & dotnet test (Join-Path $root 'tests\ParvazDM.Core.Tests\ParvazDM.Core.Tests.csproj') -c $Configuration
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
}

Step "Publishing app ($rid, self-contained)"
if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }
& dotnet publish (Join-Path $root 'src\ParvazDM.App\ParvazDM.App.csproj') -c $Configuration -r $rid -p:Platform=$Arch `
    -p:Version=$Version -p:SelfContained=true -p:WindowsAppSDKSelfContained=true -o $publish
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

function Get-Cached([string[]] $urls, $name) {
    $path = Join-Path $cache $name
    if (Test-Path $path) { return $path }
    foreach ($url in $urls) {
        for ($try = 1; $try -le 3; $try++) {
            try {
                Write-Host "    downloading $url"
                Invoke-WebRequest -Uri $url -OutFile $path -UseBasicParsing
                return $path
            } catch {
                Write-Host "    failed ($($_.Exception.Message))"
                Remove-Item $path -ErrorAction SilentlyContinue
                Start-Sleep -Seconds (3 * $try)
            }
        }
    }
    throw "Could not download $name"
}

# BtbN replaces its 'latest' release daily, so look up the current asset name instead of guessing it.
function Get-BtbNUrl([string] $pattern) {
    try {
        $rel = Invoke-RestMethod -Uri 'https://api.github.com/repos/BtbN/FFmpeg-Builds/releases/latest' -Headers @{ 'User-Agent' = 'ParvazDM-build' }
        $asset = $rel.assets | Where-Object { $_.name -like $pattern } | Select-Object -First 1
        if ($asset) { return $asset.browser_download_url }
    } catch { Write-Host "    BtbN lookup failed: $($_.Exception.Message)" }
    return $null
}

Step 'Bundling yt-dlp, FFmpeg and Deno'
New-Item -ItemType Directory -Force -Path $tools | Out-Null
if ($Arch -eq 'arm64') {
    Copy-Item (Get-Cached 'https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp_arm64.exe' 'yt-dlp_arm64.exe') (Join-Path $tools 'yt-dlp.exe')
    $ffZip = Get-Cached (@((Get-BtbNUrl 'ffmpeg-n*-winarm64-lgpl-[0-9]*.zip'), (Get-BtbNUrl 'ffmpeg-master-latest-winarm64-lgpl.zip'), 'https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-winarm64-lgpl.zip') | Where-Object { $_ }) 'ffmpeg-arm64.zip'
    $denoZip = Get-Cached 'https://github.com/denoland/deno/releases/latest/download/deno-aarch64-pc-windows-msvc.zip' 'deno-arm64.zip'
} else {
    Copy-Item (Get-Cached 'https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe' 'yt-dlp.exe') (Join-Path $tools 'yt-dlp.exe')
    $ffZip = Get-Cached (@((Get-BtbNUrl 'ffmpeg-n*-win64-lgpl-[0-9]*.zip'), (Get-BtbNUrl 'ffmpeg-master-latest-win64-lgpl.zip'), 'https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-lgpl.zip', 'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip') | Where-Object { $_ }) 'ffmpeg-x64.zip'
    $denoZip = Get-Cached 'https://github.com/denoland/deno/releases/latest/download/deno-x86_64-pc-windows-msvc.zip' 'deno-x64.zip'
}

$ffTemp = Join-Path $cache "ffmpeg-$Arch"
if (Test-Path $ffTemp) { Remove-Item -Recurse -Force $ffTemp }
Expand-Archive -Path $ffZip -DestinationPath $ffTemp
$ffBin = Get-ChildItem -Path $ffTemp -Recurse -Filter 'ffmpeg.exe' | Select-Object -First 1
Copy-Item $ffBin.FullName $tools
Copy-Item (Join-Path $ffBin.DirectoryName 'ffprobe.exe') $tools
$ffLicense = Get-ChildItem -Path $ffTemp -Recurse -Filter 'LICENSE*' | Select-Object -First 1
if ($ffLicense) { Copy-Item $ffLicense.FullName (Join-Path $tools 'FFmpeg-LICENSE.txt') }

Expand-Archive -Path $denoZip -DestinationPath $tools -Force

foreach ($exe in 'yt-dlp.exe', 'ffmpeg.exe', 'ffprobe.exe', 'deno.exe') {
    if (-not (Test-Path (Join-Path $tools $exe))) { throw "Missing bundled tool: $exe" }
}

Step 'Locating Inno Setup'
function Find-Iscc {
    $cmd = Get-Command iscc.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    foreach ($p in @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe")) {
        if (Test-Path $p) { return $p }
    }
    return $null
}
$iscc = Find-Iscc
if (-not $iscc) {
    Write-Host '    Inno Setup not found, installing'
    if (Get-Command winget -ErrorAction SilentlyContinue) {
        & winget install --id JRSoftware.InnoSetup -e --silent --accept-package-agreements --accept-source-agreements | Out-Null
    } elseif (Get-Command choco -ErrorAction SilentlyContinue) {
        & choco install innosetup -y --no-progress | Out-Null
    }
    $iscc = Find-Iscc
    if (-not $iscc) { throw 'Inno Setup 6 is required: https://jrsoftware.org/isdl.php' }
}

Step 'Building installer'
& $iscc "/DAppVersion=$Version" "/DSourceDir=$publish" "/DArch=$Arch" (Join-Path $root 'installer\ParvazDM.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup failed.' }

$setup = Get-ChildItem (Join-Path $root 'artifacts\installer') -Filter "ParvazDM-Setup-$Version-$Arch.exe" | Select-Object -First 1
Write-Host "`nDone: $($setup.FullName)" -ForegroundColor Green
