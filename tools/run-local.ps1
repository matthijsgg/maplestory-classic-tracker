<#
.SYNOPSIS
  Runs MapleTracker's shared data on this PC: the Worker with its local database, the totals, and the website,
  all at http://localhost:8787. Steps and background: docs/shared-data/LOCAL-RUN.md.

.PARAMETER Seed
  Fill the local database with dummy players first (MapleTracker.Aggregate dummy + seed).

.PARAMETER DummyFile
  A contributions.ndjson to seed instead of making a new dummy set.

.PARAMETER Fresh
  Start with an empty local database (deletes server\.wrangler\state).

.EXAMPLE
  .\tools\run-local.ps1 -Seed -Fresh     # dummy data, from scratch
  .\tools\run-local.ps1                  # whatever the app (Debug, MAPLETRACKER_POOL_DEV) has sent so far
#>
param(
    [switch]$Seed,
    [string]$DummyFile,
    [switch]$Fresh
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$server = Join-Path $root 'server'
$web = Join-Path $root 'web'
# 127.0.0.1, not localhost: wrangler listens on IPv4 only, and Windows PowerShell tries ::1 first and times out.
$url = 'http://127.0.0.1:8787'
$work = Join-Path $env:TEMP 'mapletracker-local'
New-Item -ItemType Directory -Force $work | Out-Null

function Step($text) { Write-Host "`n== $text" -ForegroundColor Cyan }

function Run($exe, [string[]]$arguments, $dir) {
    Push-Location $dir
    try {
        & $exe @arguments
        if ($LASTEXITCODE -ne 0) { throw "$exe $($arguments -join ' ') failed ($LASTEXITCODE)" }
    }
    finally { Pop-Location }
}

function Test-Worker {
    try { (Invoke-RestMethod "$url/api/health" -TimeoutSec 2).ok -eq $true } catch { $false }
}

function Start-Worker {
    $log = Join-Path $work 'worker.log'
    $p = Start-Process -FilePath 'npm.cmd' -ArgumentList 'run', 'dev' -WorkingDirectory $server -PassThru -WindowStyle Hidden `
        -RedirectStandardOutput $log -RedirectStandardError (Join-Path $work 'worker.err.log')
    for ($i = 0; $i -lt 90; $i++) {
        if (Test-Worker) { return $p }
        Start-Sleep -Seconds 1
    }
    Stop-Worker $p
    throw "The Worker didn't start; see $log"
}

function Stop-Worker($p) {
    # npm starts wrangler, which starts workerd: stop the whole tree.
    if ($p -and -not $p.HasExited) { & taskkill.exe /PID $p.Id /T /F | Out-Null }
}

if (Test-Worker) { throw "Something already answers on $url. Stop it first (it may be an earlier run of this script)." }

Step 'Worker: packages and dev settings'
if (-not (Test-Path (Join-Path $server 'node_modules'))) { Run 'npm.cmd' @('install') $server }
$vars = Join-Path $server '.dev.vars'
if (-not (Test-Path $vars)) { Copy-Item (Join-Path $server '.dev.vars.example') $vars }
if (-not (Select-String -Path $vars -Pattern '^DEV_SEED=1' -Quiet)) { Add-Content -Path $vars -Value 'DEV_SEED=1' -Encoding ascii }
if ($Fresh) { Remove-Item -Recurse -Force (Join-Path $server '.wrangler\state') -ErrorAction SilentlyContinue }

Step 'Worker: start'
$worker = Start-Worker
try {
    if ($Seed) {
        if (-not $DummyFile) {
            Step 'Dummy players'
            $DummyFile = Join-Path $work 'dummy\contributions.ndjson'
            Run 'dotnet' @('run', '--project', 'tools/MapleTracker.Aggregate', '--', 'dummy', '--out', (Join-Path $work 'dummy')) $root
        }
        Step "Seed $DummyFile"
        Run 'dotnet' @('run', '--project', 'tools/MapleTracker.Aggregate', '--', 'seed', '--to', $url, '--file', $DummyFile) $root
    }

    Step 'Totals (aggregator) into web\public'
    Run 'dotnet' @('run', '--project', 'tools/MapleTracker.Aggregate', '--', 'run', '--from', $url, '--token', 'dev-admin-token',
        '--out', 'web/public/data/v1') $root
}
finally {
    Stop-Worker $worker
}

Step 'Website: build and copy into the Worker'
if (-not (Test-Path (Join-Path $web 'node_modules'))) { Run 'npm.cmd' @('install') $web }
Run 'npm.cmd' @('run', 'build') $web
Run 'npm.cmd' @('run', 'site') $server

Step "Open http://localhost:8787  (Ctrl+C stops the Worker)"
Run 'npm.cmd' @('run', 'dev') $server
