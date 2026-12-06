#!/usr/bin/env bash
# Runs ON a Compute Engine VM, as root, started over IAP SSH by tools/cloud/deploy.sh
# (which the CD pipeline also uses). It deploys one version of the role of this VM:
#
#   sudo bash /opt/labpad/release/deploy.sh <version>
#
# 1. reads what the startup script wrote at boot (/opt/labpad/instance.env: role,
#    project, registry, endpoints) and the secrets from Secret Manager, with the VM's
#    service account,
# 2. writes them to the .env of the compose project, readable by root only,
# 3. pulls the images of <version> from Artifact Registry,
# 4. restarts the containers one service at a time, each one answering before the next
#    is touched, and fails otherwise, which fails the pipeline (and rolls it back).
set -euo pipefail

VERSION="${1:?usage: deploy.sh <version>}"
RELEASE_DIR="$(cd "$(dirname "$0")" && pwd)"

# The startup script runs at first boot; a deployment right after terraform apply
# may arrive before it has finished.
for _ in $(seq 1 60); do
    [ -f /opt/labpad/bootstrapped ] && break
    echo "[deploy] waiting for the startup script..."
    sleep 5
done
[ -f /opt/labpad/bootstrapped ] || { echo "[deploy] the startup script did not finish"; exit 1; }

# ROLE, PROJECT_ID, REGION, REGISTRY, SECRET_PREFIX and the role specific endpoints.
# shellcheck disable=SC1091
. /opt/labpad/instance.env

PROJECT_DIR="$RELEASE_DIR/$ROLE"
[ -f "$PROJECT_DIR/compose.yml" ] || { echo "No compose project for role '$ROLE' in $RELEASE_DIR"; exit 1; }

secret() {
    gcloud secrets versions access latest --project "$PROJECT_ID" --secret "$SECRET_PREFIX-$1"
}

echo "[deploy] role=$ROLE version=$VERSION"
umask 077
{
    echo "VERSION='$VERSION'"
    echo "PROJECT_ID='$PROJECT_ID'"
    echo "REGION='$REGION'"
    echo "REGISTRY='$REGISTRY'"
    if [ "$ROLE" = "edge" ]; then
        echo "WAREHOUSE_HOST='$WAREHOUSE_HOST'"
        echo "REDIS_ENDPOINT='$REDIS_ENDPOINT'"
        echo "MCP_ACCESS_TOKEN='$(secret mcp-token)'"
    else
        echo "DB_CONNECTION='$(secret db-connection)'"
    fi
} > "$PROJECT_DIR/.env"

# Artifact Registry credentials come from the VM's service account (gcloud helper).
gcloud auth configure-docker "${REGION}-docker.pkg.dev" --quiet >/dev/null 2>&1

cd "$PROJECT_DIR"
docker compose pull --quiet

wait_for() {
    local url="$1" what="$2"
    for _ in $(seq 1 60); do
        if curl -fs --max-time 2 "$url" >/dev/null; then
            echo "[deploy] $what answers"
            return 0
        fi
        sleep 2
    done
    echo "[deploy] $what did not answer at $url"
    docker compose ps
    docker compose logs --tail 40 2>/dev/null || true
    return 1
}

# One service of the role at a time, instead of the whole role going down together:
# --no-deps keeps compose from recreating the others along with it.
roll_service() {
    local service="$1" url="$2"
    docker compose up -d --no-deps "$service"
    wait_for "$url" "$service"
}

# While a node is replaced the other two keep answering, and the proxy (which retries
# on another node) keeps serving reads and writes.
roll_warehouse_nodes() {
    roll_service dw-1 http://127.0.0.1:7001/health
    roll_service dw-2 http://127.0.0.1:7002/health
    roll_service dw-3 http://127.0.0.1:7003/health
}

# One instance each, so the proxy is briefly unavailable; nginx stays up in front of
# it, and is replaced last, once what it forwards to answers.
roll_edge_services() {
    roll_service proxy http://127.0.0.1:7000/proxy/health
    roll_service mcp http://127.0.0.1:7100/health
    roll_service nginx http://127.0.0.1/nginx-health
    # Through the whole chain: nginx -> proxy -> a warehouse node -> Cloud SQL.
    wait_for http://127.0.0.1/health "a warehouse node through the proxy"
}

if [ "$ROLE" = "edge" ]; then
    roll_edge_services
else
    roll_warehouse_nodes
fi

# Containers of services that this version no longer defines; everything else is
# already on $VERSION, so this recreates nothing.
docker compose up -d --remove-orphans

# Old images are not needed for a rollback (a rollback is a deploy of the old
# version, pulled again from the registry), and the VM disk is small.
docker image prune -af --filter "until=24h" >/dev/null || true
echo "$VERSION" > /opt/labpad/current-version
echo "[deploy] $ROLE is running $VERSION"
