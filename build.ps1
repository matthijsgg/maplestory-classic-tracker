# Builds both ready-to-run versions of the tracker into .\publish:
#   publish\MapleTracker\MapleTracker.exe   one file, runs without .NET installed (~80 MB)
#   publish\MapleTracker.zip                small (~6 MB), needs the .NET 10 Desktop Runtime
# Usage (from this folder):  powershell -ExecutionPolicy Bypass -File .\build.ps1 [-Version 0.1.4]
# -Version stamps the release's version (the tag without its "v"): only a build with one looks for updates.
# Without it the build is a development build (0.0.0).

param([string]$Version = '')

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$app = 'src\MapleTracker.App'
$versionArgs = @()
if ($Version) {
    $Version = $Version.TrimStart('v', 'V')
    if ($Version -notmatch '^\d+\.\d+(\.\d+)?$') { throw "Version must look like 0.1.4, not '$Version'." }
    $versionArgs = @("-p:Version=$Version")
}

function Clear-ReleaseOutput {
    # The two builds share these folders; leftovers from one make the other come out wrong.
    Get-ChildItem src -Directory | ForEach-Object {
        foreach ($sub in 'obj\Release', 'bin\Release') {
            $path = Join-Path $_.FullName $sub
            if (Test-Path $path) { Remove-Item -Recurse -Force $path }
        }
    }
}

if (Test-Path publish) { Remove-Item -Recurse -Force publish }

Clear-ReleaseOutput
dotnet publish $app -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=none @versionArgs -o publish\MapleTracker
if ($LASTEXITCODE -ne 0) { throw 'Building the single-file version failed.' }

Clear-ReleaseOutput
dotnet publish $app -c Release --no-self-contained -p:DebugType=none @versionArgs -o publish\MapleTracker-small
if ($LASTEXITCODE -ne 0) { throw 'Building the small version failed.' }
Compress-Archive -Path publish\MapleTracker-small\* -DestinationPath publish\MapleTracker.zip -Force

Write-Host ''
Write-Host 'Done:'
Get-Item publish\MapleTracker\MapleTracker.exe, publish\MapleTracker.zip |
    ForEach-Object { Write-Host ('  {0}  ({1:N1} MB)' -f $_.FullName, ($_.Length / 1MB)) }
