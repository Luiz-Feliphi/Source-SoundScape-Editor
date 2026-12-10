<#
.SYNOPSIS
  Builds Soundscape Tool for distribution: runs the tests, publishes a self-contained single-file Windows build,
  packs the portable zip and, when Inno Setup 6 is installed, the installer.

.EXAMPLE
  ./build/publish.ps1 -Version 1.1.1
  ./build/publish.ps1 -SkipTests -Runtime win-arm64
  ./build/publish.ps1 -AllowDirty   # local test build from uncommitted changes (never publish it)
#>
param(
    [string]$Version = "1.1.1",
    [string]$Runtime = "win-x64",
    [switch]$SkipTests,
    [switch]$AllowDirty
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root "artifacts"
$publish = Join-Path $artifacts "publish-$Runtime"
Set-Location $root

# A release must be exactly one commit: the version metadata names HEAD, so uncommitted changes would ship unrecorded.
if (-not $AllowDirty -and (git status --porcelain)) {
    throw "The working tree has uncommitted changes. Commit them first, or pass -AllowDirty for a local test build."
}

if (-not $SkipTests) {
    dotnet test SoundscapeTool.sln -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "Tests failed." }
}

if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish src/SoundscapeTool.App/SoundscapeTool.App.csproj -c Release -r $Runtime --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none -p:Version=$Version -o $publish --nologo
if ($LASTEXITCODE -ne 0) { throw "Publish failed." }

Copy-Item LICENSE, THIRD-PARTY-NOTICES.md, README.md -Destination $publish

# Portable zip: portable.txt makes the app keep settings and caches in .\data next to the executable.
$portableDir = Join-Path $artifacts "SoundscapeTool-$Version-$Runtime-portable"
if (Test-Path $portableDir) { Remove-Item $portableDir -Recurse -Force }
Copy-Item $publish $portableDir -Recurse
Set-Content (Join-Path $portableDir "portable.txt") "Settings and caches are stored in the data folder next to SoundscapeTool.exe. Delete this file to use the user profile instead."
$zip = "$portableDir.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $portableDir "*") -DestinationPath $zip
Remove-Item $portableDir -Recurse -Force
Write-Host "Portable: $zip"

# Installer (optional): needs Inno Setup 6 (https://jrsoftware.org/isinfo.php).
$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if ($iscc) {
    & $iscc "/DAppVersion=$Version" "/DPublishDir=$publish" "/DOutputDir=$artifacts" (Join-Path $PSScriptRoot "installer.iss")
    if ($LASTEXITCODE -ne 0) { throw "Installer build failed." }
} else {
    Write-Host "Inno Setup 6 not found: installer skipped (the portable zip is complete)."
}
