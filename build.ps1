<#
.SYNOPSIS
  Builds SdCardCheck: tests -> self-contained publish -> portable zip -> NSIS installer.
  (Messages are in English on purpose: Windows PowerShell 5.1 misreads UTF-8 scripts without a BOM.)
.EXAMPLE
  .\build.ps1                 # everything: dist\SdCardCheck-Setup-<ver>.exe + dist\SdCardCheck-Portable-<ver>.zip
  .\build.ps1 -SkipTests      # skip unit tests
  .\build.ps1 -NoInstaller    # publish + portable zip only (no NSIS needed)
#>
param(
    [switch]$SkipTests,
    [switch]$NoInstaller,
    [string]$Configuration = 'Release'
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

function Find-Tool([string]$name, [string[]]$candidates) {
    $cmd = Get-Command $name -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    foreach ($c in $candidates) { if (Test-Path $c) { return $c } }
    return $null
}

$dotnet = Find-Tool 'dotnet' @(
    "$env:LOCALAPPDATA\Microsoft\dotnet\dotnet.exe",
    "$env:ProgramFiles\dotnet\dotnet.exe")
if (-not $dotnet) { throw '.NET SDK not found. Install the .NET 10 SDK from https://dot.net' }

[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props') -Encoding UTF8
$version = "$($props.Project.PropertyGroup.Version)".Trim()
Write-Host "== SdCardCheck $version ($Configuration) ==" -ForegroundColor Cyan

if (-not $SkipTests) {
    Write-Host '-- test' -ForegroundColor Cyan
    & $dotnet test (Join-Path $root 'SdCardCheck.sln') -c $Configuration --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
}

Write-Host '-- publish (self-contained, single file, win-x64)' -ForegroundColor Cyan
$publish = Join-Path $root 'publish'
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
& $dotnet publish (Join-Path $root 'src\SdCardCheck.App\SdCardCheck.App.csproj') `
    -c $Configuration -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none -o $publish --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
$exe = Join-Path $publish 'SdCardCheck.exe'
if (-not (Test-Path $exe)) { throw "Publish did not produce $exe" }
# MIT license text ships with every binary copy (installer and portable zip).
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $publish 'LICENSE.txt')
Write-Host ("   {0} ({1:N1} MB)" -f $exe, ((Get-Item $exe).Length / 1MB))

$dist = Join-Path $root 'dist'
New-Item -ItemType Directory -Force $dist | Out-Null

Write-Host '-- portable zip' -ForegroundColor Cyan
# portable.txt next to the exe switches the app to portable mode (data kept in .\data).
$stage = Join-Path $root 'obj\portable\SdCardCheck'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null
Copy-Item (Join-Path $publish '*') $stage -Recurse
Copy-Item (Join-Path $root 'installer\portable.txt') $stage
$zip = Join-Path $dist "SdCardCheck-Portable-$version.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path $stage -DestinationPath $zip -CompressionLevel Optimal
Write-Host ("   {0} ({1:N1} MB)" -f $zip, ((Get-Item $zip).Length / 1MB))

if (-not $NoInstaller) {
    Write-Host '-- installer (NSIS)' -ForegroundColor Cyan
    $makensis = Find-Tool 'makensis' @(
        "${env:ProgramFiles(x86)}\NSIS\makensis.exe",
        "$env:ProgramFiles\NSIS\makensis.exe")
    if (-not $makensis) { throw 'NSIS (makensis.exe) not found. Install it from https://nsis.sourceforge.io or pass -NoInstaller.' }
    $icon = Join-Path $root 'assets\app.ico'
    & $makensis /V2 /INPUTCHARSET UTF8 "/DVERSION=$version" "/DPUBLISH_DIR=$publish" "/DOUT_DIR=$dist" "/DICON=$icon" `
        (Join-Path $root 'installer\SdCardCheck.nsi')
    if ($LASTEXITCODE -ne 0) { throw 'NSIS build failed.' }
    $setup = Join-Path $dist "SdCardCheck-Setup-$version.exe"
    Write-Host ("   {0} ({1:N1} MB)" -f $setup, ((Get-Item $setup).Length / 1MB))
}
Write-Host 'Done.' -ForegroundColor Green
