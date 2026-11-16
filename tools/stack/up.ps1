# Starts the part 3 stack (Windows PowerShell or PowerShell 7), from the repository root:
#
#   powershell -ExecutionPolicy Bypass -File tools/stack/up.ps1
#
# Brings up Redis, the three warehouse nodes and the proxy, waits until a node answers
# through the proxy, and prints how to add receivers and senders by hand. It starts no
# client itself: those are interactive and are added one terminal at a time.

$ErrorActionPreference = 'Continue'
Set-Location (git rev-parse --show-toplevel)

# Stop at once if a tool is missing, instead of waiting for a proxy that never started.
if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
    throw "'docker' was not found. Install Docker Desktop, reopen the terminal and run again."
}
docker info *> $null
if ($LASTEXITCODE -ne 0) { throw "Docker is installed but not running. Start Docker Desktop and wait for 'Engine running'." }

Write-Host "Starting Redis, the warehouse nodes and the proxy..."
docker compose up -d --build redis dw-1 dw-2 dw-3 proxy
if ($LASTEXITCODE -ne 0) { throw "docker compose up failed" }

function Wait-ForUrl([string] $url, [string] $mustContain, [string] $what) {
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        try {
            $reply = Invoke-RestMethod -Uri $url -TimeoutSec 2 | ConvertTo-Json -Compress
            if ($reply -match $mustContain) { return }
        }
        catch { }
        Start-Sleep -Seconds 1
    }
    throw "$what did not answer at $url"
}

Write-Host "Waiting for the proxy..."
Wait-ForUrl "http://localhost:7000/proxy/health" '"status":"ok"' "The proxy"

# The proxy answers before the nodes do: it is up as soon as Kestrel binds, while a
# node is only ready once it has created or opened the shared store.
Write-Host "Waiting for a warehouse node..."
Wait-ForUrl "http://localhost:7000/health" '"status":"ok"' "No warehouse node"

Write-Host @'

The stack is up: http://localhost:7000 (proxy), dw-1 also on http://localhost:7001.

Add a receiver, one per terminal (it asks for a name, its subjects and the format):

  docker compose run --rm receiver-http

or without the questions:

  docker compose run --rm -e WAREHOUSE_FORMAT=json -e RECEIVER_NAME=alice -e RECEIVER_SUBJECTS=orders receiver-http
  docker compose run --rm -e WAREHOUSE_FORMAT=xml -e RECEIVER_NAME=bob -e RECEIVER_SUBJECTS=orders,billing receiver-http

Add a sender (it asks for the subjects and the content of every message):

  docker compose run --rm sender-http

Watch what happened:

  curl http://localhost:7000/messages?limit=5
  curl http://localhost:7000/metrics
  docker compose run --rm --no-deps --entrypoint sh receiver-http -c 'ls /data && cat /data/effects-http-*.log'

Stop it with: powershell -ExecutionPolicy Bypass -File tools/stack/down.ps1
'@
