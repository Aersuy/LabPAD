#!/usr/bin/env bash
# Runs ON an EC2 instance, as root, started by SSM Run Command (tools/cloud/deploy.sh,
# which the CD pipeline also uses). It deploys one version of the role of this instance:
#
#   bash /opt/labpad/release/deploy.sh <version>
#
# 1. reads what Terraform wrote at boot (/opt/labpad/instance.env: role, region,
#    registry, endpoints) and the secrets from SSM Parameter Store,
# 2. writes them to the .env of the compose project, readable by root only,
# 3. pulls the images of <version> from ECR and (re)starts the containers,
# 4. waits until the services answer, and fails otherwise, which fails the pipeline.
set -euo pipefail

VERSION="${1:?usage: deploy.sh <version>}"
RELEASE_DIR="$(cd "$(dirname "$0")" && pwd)"

# ROLE, AWS_REGION, REGISTRY, LOG_GROUP, PARAM_PREFIX and the role specific endpoints.
# shellcheck disable=SC1091
. /opt/labpad/instance.env

PROJECT_DIR="$RELEASE_DIR/$ROLE"
[ -f "$PROJECT_DIR/compose.yml" ] || { echo "No compose project for role '$ROLE' in $RELEASE_DIR"; exit 1; }

parameter() {
    aws ssm get-parameter --region "$AWS_REGION" --with-decryption \
        --name "$PARAM_PREFIX/$1" --query Parameter.Value --output text
}

echo "[deploy] role=$ROLE version=$VERSION"
umask 077
{
    echo "VERSION='$VERSION'"
    echo "AWS_REGION='$AWS_REGION'"
    echo "REGISTRY='$REGISTRY'"
    echo "LOG_GROUP='$LOG_GROUP'"
    if [ "$ROLE" = "edge" ]; then
        echo "WAREHOUSE_HOST='$WAREHOUSE_HOST'"
        echo "REDIS_ENDPOINT='$REDIS_ENDPOINT'"
        echo "MCP_ACCESS_TOKEN='$(parameter mcp-token)'"
    else
        echo "DB_CONNECTION='$(parameter db-connection)'"
    fi
} > "$PROJECT_DIR/.env"

echo "[deploy] logging in to $REGISTRY"
aws ecr get-login-password --region "$AWS_REGION" | docker login --username AWS --password-stdin "$REGISTRY"

cd "$PROJECT_DIR"
docker compose pull --quiet
docker compose up -d --remove-orphans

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
    docker compose logs --tail 40
    return 1
}

if [ "$ROLE" = "edge" ]; then
    wait_for http://127.0.0.1/nginx-health "nginx"
    wait_for http://127.0.0.1:7000/proxy/health "proxy"
    wait_for http://127.0.0.1:7100/health "mcp"
    # Through the whole chain: nginx -> proxy -> a warehouse node -> RDS.
    wait_for http://127.0.0.1/health "a warehouse node through the proxy"
else
    wait_for http://127.0.0.1:7001/health "dw-1"
    wait_for http://127.0.0.1:7002/health "dw-2"
    wait_for http://127.0.0.1:7003/health "dw-3"
fi

# Old images are not needed for a rollback (a rollback is a deploy of the old
# version, pulled again from ECR), and the instance disk is small.
docker image prune -af --filter "until=24h" >/dev/null || true
echo "$VERSION" > /opt/labpad/current-version
echo "[deploy] $ROLE is running $VERSION"
