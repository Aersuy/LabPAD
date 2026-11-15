# Evidence run for part 3 (Windows PowerShell or PowerShell 7), from the repository root:
#
#   powershell -ExecutionPolicy Bypass -File tools/evidence/run-evidence.ps1
#
# Recreates the warehouse nodes, Redis and the proxy (fresh metrics, logs and cache),
# runs every LoadTest scenario (dw-1 healthy / slow / unavailable, each with and without
# the proxy cache) and collects into doc/results/<timestamp>/:
#   summary.md, summary.csv     the comparison table
#   <scenario>.json             client percentiles + proxy counters per scenario
#   console.txt                 what LoadTest printed
#   proxy.log, dw-*.log         the application logs (FileLogger)
#   docker-logs.txt             docker compose logs of the same services
#   commit.txt, stack.txt       which code and which containers were measured
# Requires Docker Desktop running and the .NET 9 SDK.

$ErrorActionPreference = 'Continue'
Set-Location (git rev-parse --show-toplevel)

# Stop at once if a tool is missing, instead of waiting for a proxy that never started.
foreach ($tool in 'docker', 'dotnet') {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) {
        throw "'$tool' was not found. Install it (Docker Desktop / .NET 9 SDK), reopen the terminal and run again."
    }
}
docker info *> $null
if ($LASTEXITCODE -ne 0) { throw "Docker is installed but not running. Start Docker Desktop and wait for 'Engine running'." }

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$out = "doc/results/$stamp"
New-Item -ItemType Directory -Force $out | Out-Null

# Recreating the containers is not enough: the store and the logs live on named
# volumes, so without this a run would start on the data the previous one left and the
# scenarios would not be comparable between runs. Only the part 3 volumes are touched.
Write-Host "Emptying the store and the logs of the previous run..."
docker compose rm -sf redis dw-1 dw-2 dw-3 proxy *> $null
docker compose run --rm --no-deps --entrypoint sh dw-1 -c 'rm -f /app/data/warehouse.db* /app/data/*.log'
if ($LASTEXITCODE -ne 0) { throw "could not empty the warehouse volume" }
docker compose run --rm --no-deps --entrypoint sh proxy -c 'rm -f /app/data/*.log'
if ($LASTEXITCODE -ne 0) { throw "could not empty the proxy volume" }

Write-Host "Starting a fresh stack..."
docker compose up -d --build --force-recreate redis dw-1 dw-2 dw-3 proxy
if ($LASTEXITCODE -ne 0) { throw "docker compose up failed" }

Write-Host "Waiting for the proxy..."
$ready = $false
for ($i = 0; $i -lt 60 -and -not $ready; $i++) {
    try { Invoke-RestMethod -Uri 'http://localhost:7000/proxy/health' -TimeoutSec 2 | Out-Null; $ready = $true }
    catch { Start-Sleep -Seconds 1 }
}
if (-not $ready) { throw "The proxy did not answer on http://localhost:7000" }

$env:LOAD_RESULTS_DIR = $out
dotnet run --project tools/LoadTest -c Release -- --scenarios | Tee-Object -FilePath "$out/console.txt"
$loadExit = $LASTEXITCODE

git rev-parse HEAD | Out-File -Encoding utf8 "$out/commit.txt"
docker compose ps | Out-File -Encoding utf8 "$out/stack.txt"
docker compose logs --no-color --timestamps proxy redis dw-1 dw-2 dw-3 | Out-File -Encoding utf8 "$out/docker-logs.txt"
docker compose cp proxy:/app/data/proxy.log "$out/proxy.log"
foreach ($node in 'dw-1', 'dw-2', 'dw-3') {
    docker compose cp "${node}:/app/data/$node.log" "$out/$node.log"
}

if ($loadExit -ne 0) { Write-Host "LoadTest exited with $loadExit, see $out/console.txt" }
Write-Host "Evidence written to $out"
