#!/usr/bin/env bash
# Smoke test of the deployed system, through the public HTTPS URL only, so it checks
# what a client actually gets: the whole chain (Cloud Run -> nginx -> proxy -> node ->
# Cloud SQL) and that the lab instruments stay off the internet.
#
#   bash tools/cloud/smoke-test.sh [url]      (default: PUBLIC_URL of the target)
#
# tools/cloud/deploy.sh runs it after every delivery (a failure fails the pipeline and
# rolls the VMs back) and tools/cloud/collect-evidence.sh keeps its output under
# doc/results/. Exit code 0 only if every check passed.
set -uo pipefail
cd "$(git rev-parse --show-toplevel)"
. tools/cloud/lib.sh

URL="${1:-}"
if [ -z "$URL" ]; then
    load_target
    [ -n "${PUBLIC_URL:-}" ] || { echo "No url given and deploy/gcp-target.env has no PUBLIC_URL"; exit 1; }
    URL="$PUBLIC_URL"
fi
FAILURES=0

status_of() {
    curl -s -o /dev/null -w '%{http_code}' --max-time 10 "$1"
}

# The gateway scales to zero and the proxy opens its connections lazily, so the first
# request of a cold chain can still be refused after /health already answers.
body_of() {
    local url="$1" body=""
    for _ in 1 2 3; do
        body="$(curl -fs --max-time 10 "$url")" && break
        sleep 2
    done
    printf '%s' "$body"
}

excerpt() {
    printf '%.120s' "$1" | tr -d '\n'
}

fail() {
    echo "  FAIL  $1"
    FAILURES=$((FAILURES + 1))
}

check_body() {
    local path="$1" expected="$2" what="$3" body
    body="$(body_of "$URL$path")"
    case "$body" in
        *"$expected"*) echo "  ok    $what: $(excerpt "$body")" ;;
        *) fail "$what ($path): expected '$expected', got '$(excerpt "$body")'" ;;
    esac
}

check_status() {
    local path="$1" expected="$2" what="$3" code
    code="$(status_of "$URL$path")"
    if [ "$code" = "$expected" ]; then
        echo "  ok    $what ($path -> $code)"
    else
        fail "$what ($path -> $code, expected $expected)"
    fi
}

# A delivery has just restarted the containers; the gateway may also be cold.
wait_until_answering() {
    for _ in $(seq 1 20); do
        [ "$(status_of "$URL/health")" = "200" ] && return 0
        echo "  waiting for $URL to answer..."
        sleep 3
    done
    fail "the system does not answer at $URL/health"
    return 1
}

check_the_system_works() {
    check_body /health '"status":"ok"' "a warehouse node answers through the gateway"
    check_body /proxy/upstreams '"name":"dw-3"' "the proxy knows its three nodes"
    check_body '/messages?limit=1' '"total"' "the store answers a read"
    check_body /metrics '"cacheHits"' "the proxy reports its metrics"
}

check_the_instruments_are_private() {
    check_status /admin/fault 403 "fault injection is not public"
    check_status /proxy/admin/cache 403 "the cache switch is not public"
    check_status /mcp/not-the-token 404 "the MCP server refuses a wrong token"
}

echo "Smoke test of $URL ($(date -u '+%Y-%m-%dT%H:%M:%SZ'))"
if wait_until_answering; then
    check_the_system_works
    check_the_instruments_are_private
fi

if [ "$FAILURES" -eq 0 ]; then
    echo "Smoke test passed"
    exit 0
fi
echo "Smoke test failed: $FAILURES check(s)"
exit 1
