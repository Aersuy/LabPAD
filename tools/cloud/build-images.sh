#!/usr/bin/env bash
# Builds the three service images of part 4 and pushes them to Amazon ECR, tagged with
# the version (the commit) and "latest". Used by the CD job and by hand:
#
#   bash tools/cloud/build-images.sh [version]      (default: the current commit)
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
. tools/cloud/lib.sh
load_target
require_aws

VERSION="${1:-$(git rev-parse --short=12 HEAD)}"
REGISTRY="$(registry)"

echo "Logging in to $REGISTRY"
aws ecr get-login-password | docker login --username AWS --password-stdin "$REGISTRY"

# image name -> Dockerfile; the context is the repository root, as in docker-compose.yml.
build() {
    local image="$1" dockerfile="$2"
    local target="$REGISTRY/$PROJECT/$image"
    echo "Building $target:$VERSION"
    docker build -f "$dockerfile" -t "$target:$VERSION" -t "$target:latest" .
    docker push "$target:$VERSION"
    docker push "$target:latest"
}

build data-warehouse src/integration-service/DataWarehouse/Dockerfile
build reverse-proxy  src/integration-service/ReverseProxy/Dockerfile
build warehouse-mcp  src/integration-service/WarehouseMcp/Dockerfile
echo "Pushed version $VERSION"
