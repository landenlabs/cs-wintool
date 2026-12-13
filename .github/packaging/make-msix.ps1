<#
.SYNOPSIS
  Packs published wintool.exe builds into unsigned MSIX packages (one per architecture).

.DESCRIPTION
  Shared by .github/workflows/publish.yml and build.bat so CI and local builds produce the same packages.
  Expects <ArtifactsDir>\win-<arch>\wintool.exe from `dotnet publish` and writes
  <ArtifactsDir>\msix\WinTool-<version>-<arch>.msix.

  The packages are unsigned on purpose: the Microsoft Store re-signs MSIX packages with Microsoft's
  certificate. To sideload one without the Store, sign it with a certificate whose subject matches
  MSIX_PUBLISHER, or enable Developer Mode and register the loose layout in msix\package-<arch>:
      Add-AppxPackage -Register .\artifacts\msix\package-x64\AppxManifest.xml

  Package identity comes from the environment variables MSIX_IDENTITY_NAME, MSIX_PUBLISHER and
  MSIX_PUBLISHER_DISPLAY_NAME (repo Variables in CI). They must match Partner Center > Product identity.
#>
param(
    [string[]] $Arch = @('x64', 'arm64'),
    [string] $ArtifactsDir = (Join-Path $PSScriptRoot '..\..\artifacts'),
    [string] $Version
)

$ErrorActionPreference = 'Stop'
$repo = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$ArtifactsDir = [IO.Path]::GetFullPath($ArtifactsDir)

if (-not $Version) {
    $csproj = Join-Path $repo 'src\WinTool\WinTool.csproj'
    $Version = (Select-Xml -Path $csproj -XPath '//Project/PropertyGroup/Version').Node.InnerText
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version '$Version' must be major.minor.patch." }
$msixVersion = "$Version.0"

# makeappx ships with the Windows SDK, which is installed on windows-latest runners and with
# Visual Studio, but its bin folder is not on PATH.
$makeappx = (Get-Command makeappx.exe -ErrorAction SilentlyContinue).Source
if (-not $makeappx) {
    $root = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    $makeappx = Get-ChildItem $root -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '^10\.' } |
        Sort-Object { [version]$_.Name } -Descending |
        ForEach-Object { Join-Path $_.FullName 'x64\makeappx.exe' } |
        Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $makeappx) { throw "makeappx.exe not found. Install the Windows SDK (Visual Studio Installer > Individual components)." }

# Identity must match Partner Center > Product identity. Fallbacks only allow a local/test build.
$idName    = if ($env:MSIX_IDENTITY_NAME) { $env:MSIX_IDENTITY_NAME } else { 'LanDenLabs.WinTool' }
$publisher = if ($env:MSIX_PUBLISHER) { $env:MSIX_PUBLISHER } else { 'CN=6814ED37-752E-4806-BC75-6CDF85ABDA72' }
$pubName   = if ($env:MSIX_PUBLISHER_DISPLAY_NAME) { $env:MSIX_PUBLISHER_DISPLAY_NAME } else { 'LanDen Labs' }
if (-not $env:MSIX_IDENTITY_NAME -or -not $env:MSIX_PUBLISHER) {
    $msg = 'MSIX_IDENTITY_NAME / MSIX_PUBLISHER not set - MSIX uses a placeholder identity that Partner Center will reject.'
    if ($env:GITHUB_ACTIONS) { Write-Host "::warning::$msg" } else { Write-Warning $msg }
}

$template = Get-Content (Join-Path $PSScriptRoot 'AppxManifest.xml') -Raw
$msixDir = Join-Path $ArtifactsDir 'msix'
New-Item -ItemType Directory -Path $msixDir -Force | Out-Null

foreach ($a in $Arch) {
    $exe = Join-Path $ArtifactsDir "win-$a\wintool.exe"
    if (-not (Test-Path $exe)) { throw "$exe not found. Run dotnet publish for win-$a first." }

    $packageDir = Join-Path $msixDir "package-$a"
    if (Test-Path $packageDir) { Remove-Item $packageDir -Recurse -Force }
    New-Item -ItemType Directory -Path $packageDir | Out-Null

    Copy-Item $exe -Destination $packageDir
    Copy-Item (Join-Path $PSScriptRoot 'Assets') -Destination $packageDir -Recurse
    Copy-Item (Join-Path $repo 'LICENSE') -Destination $packageDir

    $manifest = $template.Replace('{VERSION}', $msixVersion).
        Replace('{ARCH}', $a).
        Replace('{IDENTITY_NAME}', [Security.SecurityElement]::Escape($idName)).
        Replace('{PUBLISHER}', [Security.SecurityElement]::Escape($publisher)).
        Replace('{PUBLISHER_DISPLAY_NAME}', [Security.SecurityElement]::Escape($pubName))
    Set-Content (Join-Path $packageDir 'AppxManifest.xml') $manifest -Encoding utf8

    $msixPath = Join-Path $msixDir "WinTool-$Version-$a.msix"
    & $makeappx pack /o /d $packageDir /p $msixPath | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "makeappx failed for $a (exit $LASTEXITCODE)." }
    Write-Host "MSIX: $msixPath"
}
