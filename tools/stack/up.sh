#!/usr/bin/env bash
# Starts the part 3 stack (Linux, macOS, Git Bash), from anywhere in the repository:
#
#   bash tools/stack/up.sh
#
# Brings up Redis, the three warehouse nodes and the proxy, waits until a node answers
# through the proxy, and prints how to add receivers and senders by hand. It starts no
# client itself: those are interactive and are added one terminal at a time.
set -uo pipefail
cd "$(git rev-parse --show-toplevel)"

# Stop at once if a tool is missing, instead of waiting for a proxy that never started.
for tool in docker curl; do
  command -v "$tool" >/dev/null || { echo "'$tool' was not found, install it and run again"; exit 1; }
done
docker info >/dev/null 2>&1 || { echo "Docker is installed but not running, start it and run again"; exit 1; }

echo "Starting Redis, the warehouse nodes and the proxy..."
docker compose up -d --build redis dw-1 dw-2 dw-3 proxy || { echo "docker compose up failed"; exit 1; }

echo "Waiting for the proxy..."
for _ in $(seq 1 60); do
  curl -fs http://localhost:7000/proxy/health >/dev/null && break
  sleep 1
done
curl -fs http://localhost:7000/proxy/health >/dev/null || { echo "The proxy did not answer on http://localhost:7000"; exit 1; }

# The proxy answers before the nodes do: it is up as soon as Kestrel binds, while a
# node is only ready once it has created or opened the shared store.
echo "Waiting for a warehouse node..."
for _ in $(seq 1 60); do
  curl -fs http://localhost:7000/health | grep -q '"status":"ok"' && break
  sleep 1
done
curl -fs http://localhost:7000/health | grep -q '"status":"ok"' \
  || { echo "No warehouse node answered through the proxy"; exit 1; }

cat <<'EOF'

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

Stop it with: bash tools/stack/down.sh
EOF
