# Builds the tracker's installer into .\publish\Releases, with Velopack (https://velopack.io):
#   MapleTracker-win-Setup.exe        the installer: what new players download and run (no admin rights needed)
#   MapleTracker-win-Portable.zip     the same program without installing: unzip anywhere and run MapleTracker.exe
#   MapleTracker-<version>-full.nupkg, -delta.nupkg, releases.win.json, RELEASES
#                                     the update files: they go on the GitHub release, next to the installer
#   assets.win.json                   lists this version's files (the folder may also hold the previous version's)
# publish\MapleTracker holds the program itself (MapleTracker.exe and its files; runs without .NET installed).
#
# Needs the .NET 10 SDK and vpk, Velopack's packer:  dotnet tool install -g vpk --version 1.2.161
# (keep that version the same as the Velopack package in src\MapleTracker.App\MapleTracker.App.csproj).
#
# Usage (from this folder):
#   powershell -ExecutionPolicy Bypass -File .\build.ps1 [-Version 0.1.4] [-DeltaFromGitHub] [-SignParams '...']
# -Version          stamps the release's version (the tag without its "v"): only a build with one looks for updates.
#                   Without it the build is a development build (0.0.0).
# -DeltaFromGitHub  first downloads the newest release from GitHub, so the build also makes a delta package: the small
#                   download that brings an installed copy from that version to this one. The release workflow uses
#                   it. ($env:GITHUB_TOKEN is sent to GitHub when set.)
# -SignParams       signs the installer and the program with signtool, e.g. '/a /fd sha256 /tr http://timestamp.digicert.com /td sha256'.
#                   Unsigned builds work, but Windows SmartScreen warns about them until they are known.

param(
    [string]$Version = '',
    [switch]$DeltaFromGitHub,
    [string]$SignParams = ''
)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$app = 'src\MapleTracker.App'
$packId = 'MapleTracker'          # never change: installed copies find their updates by it (installs to %LOCALAPPDATA%\MapleTracker)
$repoUrl = 'https://github.com/matthijsgg/maplestory-classic-tracker'

$versionArgs = @()
if ($Version) {
    $Version = $Version.TrimStart('v', 'V')
    if ($Version -notmatch '^\d+\.\d+(\.\d+)?$') { throw "Version must look like 0.1.4, not '$Version'." }
    if ($Version -notmatch '^\d+\.\d+\.\d+$') { $Version = "$Version.0" }   # Velopack needs all three numbers
    $versionArgs = @("-p:Version=$Version")
}
$packVersion = if ($Version) { $Version } else { '0.0.0' }

if (-not (Get-Command vpk -ErrorAction SilentlyContinue)) {
    throw 'vpk not found. Install it with:  dotnet tool install -g vpk --version 1.2.161'
}

if (Test-Path publish) { Remove-Item -Recurse -Force publish }
Get-ChildItem src -Directory | ForEach-Object {
    foreach ($sub in 'obj\Release', 'bin\Release') {
        $path = Join-Path $_.FullName $sub
        if (Test-Path $path) { Remove-Item -Recurse -Force $path }
    }
}

# A normal folder, not one self-extracting exe: deltas between versions stay small, and virus scanners are calmer.
dotnet publish $app -c Release -r win-x64 --self-contained true -p:DebugType=none @versionArgs -o publish\MapleTracker
if ($LASTEXITCODE -ne 0) { throw 'Building MapleTracker failed.' }

$releases = 'publish\Releases'
if ($DeltaFromGitHub) {
    $tokenArgs = if ($env:GITHUB_TOKEN) { @('--token', $env:GITHUB_TOKEN) } else { @() }
    # Finds nothing before the first release made this way: that release then simply has no delta.
    vpk download github --repoUrl $repoUrl --channel win -o $releases @tokenArgs
    if ($LASTEXITCODE -ne 0) { throw 'Downloading the previous release from GitHub failed.' }
}

$signArgs = if ($SignParams) { @('--signParams', $SignParams) } else { @() }
vpk pack --packId $packId --packVersion $packVersion --packDir publish\MapleTracker --mainExe MapleTracker.exe --runtime win-x64 `
    --icon src\MapleTracker.App\MapleTracker.ico `
    --packTitle MapleTracker --packAuthors matthijsgg --channel win -o $releases @signArgs
if ($LASTEXITCODE -ne 0) { throw 'Packing the installer failed.' }

Write-Host ''
Write-Host "Done (version $packVersion):"
Get-ChildItem $releases -File | ForEach-Object { Write-Host ('  {0}  ({1:N1} MB)' -f $_.FullName, ($_.Length / 1MB)) }
