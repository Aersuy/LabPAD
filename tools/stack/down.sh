#!/usr/bin/env bash
# Stops the part 3 stack (Linux, macOS, Git Bash), from anywhere in the repository:
#
#   bash tools/stack/down.sh
#
# Only the part 3 services are stopped, and no volume is removed: the brokers of parts
# 1 and 2 keep running if they were, and the warehouse store survives the restart.
# To start over from an empty store, run tools/evidence/run-evidence.sh, which empties
# it on purpose.
set -uo pipefail
cd "$(git rev-parse --show-toplevel)"

. tools/lib/require-docker.sh
docker_is_reachable || { explain_unreachable_docker; echo "Nothing was stopped."; exit 1; }

docker compose stop proxy-2 proxy dw-1 dw-2 dw-3 redis
echo "Stopped. The interactive clients, if any are still open, end with Ctrl+C."
