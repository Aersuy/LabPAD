# Stops the part 3 stack (Windows PowerShell or PowerShell 7), from the repository root:
#
#   powershell -ExecutionPolicy Bypass -File tools/stack/down.ps1
#
# Only the part 3 services are stopped, and no volume is removed: the brokers of parts
# 1 and 2 keep running if they were, and the warehouse store survives the restart.
# To start over from an empty store, run tools/evidence/run-evidence.ps1, which empties
# it on purpose.

$ErrorActionPreference = 'Continue'
Set-Location (git rev-parse --show-toplevel)

if (-not (Get-Command docker -ErrorAction SilentlyContinue)) { throw "'docker' was not found" }
docker info *> $null
if ($LASTEXITCODE -ne 0) {
    Write-Host "Docker is not running, nothing to stop."
    return
}

docker compose stop proxy-2 proxy dw-1 dw-2 dw-3 redis
Write-Host "Stopped. The interactive clients, if any are still open, end with Ctrl+C."
