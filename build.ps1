<#
.SYNOPSIS
  SD카드 점검 도구 빌드 스크립트: 테스트 → 게시(self-contained) → NSIS 설치 파일.
.EXAMPLE
  .\build.ps1                 # 전체
  .\build.ps1 -SkipTests      # 테스트 생략
  .\build.ps1 -NoInstaller    # 설치 파일 생략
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
if (-not $dotnet) { throw '.NET SDK를 찾을 수 없습니다. https://dot.net 에서 .NET 10 SDK를 설치하세요.' }

[xml]$props = Get-Content (Join-Path $root 'Directory.Build.props')
$version = $props.Project.PropertyGroup.Version
Write-Host "== SdCardCheck $version ($Configuration) ==" -ForegroundColor Cyan

if (-not $SkipTests) {
    Write-Host '-- 테스트' -ForegroundColor Cyan
    & $dotnet test (Join-Path $root 'SdCardCheck.sln') -c $Configuration --nologo -v q
    if ($LASTEXITCODE -ne 0) { throw '테스트 실패' }
}

Write-Host '-- 게시' -ForegroundColor Cyan
$publish = Join-Path $root 'publish'
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
& $dotnet publish (Join-Path $root 'src\SdCardCheck.App\SdCardCheck.App.csproj') `
    -c $Configuration -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:DebugType=none -o $publish --nologo -v q
if ($LASTEXITCODE -ne 0) { throw '게시 실패' }
Write-Host "   $publish\SdCardCheck.exe"

if (-not $NoInstaller) {
    Write-Host '-- 설치 파일(NSIS)' -ForegroundColor Cyan
    $nsi = Join-Path $root 'installer\SdCardCheck.nsi'
    if (-not (Test-Path $nsi)) { throw "설치 스크립트가 없습니다: $nsi" }
    $makensis = Find-Tool 'makensis' @(
        "${env:ProgramFiles(x86)}\NSIS\makensis.exe",
        "$env:ProgramFiles\NSIS\makensis.exe")
    if (-not $makensis) { throw 'NSIS(makensis.exe)를 찾을 수 없습니다. https://nsis.sourceforge.io' }
    $dist = Join-Path $root 'dist'
    New-Item -ItemType Directory -Force $dist | Out-Null
    & $makensis /V2 /INPUTCHARSET UTF8 "/DVERSION=$version" "/DPUBLISH_DIR=$publish" "/DOUT_DIR=$dist" $nsi
    if ($LASTEXITCODE -ne 0) { throw 'NSIS 빌드 실패' }
    Write-Host "   $dist\SdCardCheck-Setup-$version.exe"
}
Write-Host '완료' -ForegroundColor Green
