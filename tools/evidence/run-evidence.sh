#!/usr/bin/env bash
# Evidence run for part 3 (Linux, macOS, Git Bash), from the repository root:
#
#   bash tools/evidence/run-evidence.sh
#
# Same steps and output as run-evidence.ps1: recreates the warehouse nodes, Redis and
# the proxy, runs every LoadTest scenario and collects the results and the logs into
# doc/results/<timestamp>/. Requires Docker and the .NET 9 SDK.
set -uo pipefail
cd "$(git rev-parse --show-toplevel)"

# Stop at once if a tool is missing, instead of waiting for a proxy that never started.
for tool in docker dotnet curl; do
  command -v "$tool" >/dev/null || { echo "'$tool' was not found, install it and run again"; exit 1; }
done
docker info >/dev/null 2>&1 || { echo "Docker is installed but not running, start it and run again"; exit 1; }

out="doc/results/$(date +%Y%m%d-%H%M%S)"
mkdir -p "$out"

# Recreating the containers is not enough: the store and the logs live on named
# volumes, so without this a run would start on the data the previous one left and the
# scenarios would not be comparable between runs. Only the part 3 volumes are touched.
echo "Emptying the store and the logs of the previous run..."
docker compose rm -sf redis dw-1 dw-2 dw-3 proxy >/dev/null 2>&1
docker compose run --rm --no-deps --entrypoint sh dw-1 -c 'rm -f /app/data/warehouse.db* /app/data/*.log'   || { echo "could not empty the warehouse volume"; exit 1; }
docker compose run --rm --no-deps --entrypoint sh proxy -c 'rm -f /app/data/*.log'   || { echo "could not empty the proxy volume"; exit 1; }

echo "Starting a fresh stack..."
docker compose up -d --build --force-recreate redis dw-1 dw-2 dw-3 proxy || { echo "docker compose up failed"; exit 1; }

echo "Waiting for the proxy..."
for _ in $(seq 1 60); do
  curl -fs http://localhost:7000/proxy/health >/dev/null && break
  sleep 1
done
curl -fs http://localhost:7000/proxy/health >/dev/null || { echo "The proxy did not answer on http://localhost:7000"; exit 1; }

LOAD_RESULTS_DIR="$out" dotnet run --project tools/LoadTest -c Release -- --scenarios | tee "$out/console.txt"
load_exit=${PIPESTATUS[0]}

git rev-parse HEAD > "$out/commit.txt"
docker compose ps > "$out/stack.txt"
docker compose logs --no-color --timestamps proxy redis dw-1 dw-2 dw-3 > "$out/docker-logs.txt"
docker compose cp proxy:/app/data/proxy.log "$out/proxy.log"
for node in dw-1 dw-2 dw-3; do
  docker compose cp "$node:/app/data/$node.log" "$out/$node.log"
done

[ "$load_exit" -ne 0 ] && echo "LoadTest exited with $load_exit, see $out/console.txt"
echo "Evidence written to $out"
