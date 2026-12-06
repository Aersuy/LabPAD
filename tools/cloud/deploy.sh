#!/usr/bin/env bash
# Deploys one version (images already in Artifact Registry, see build-images.sh) to
# the two VMs. Used by the CD job and by hand:
#
#   bash tools/cloud/deploy.sh [version]      (default: the current commit)
#
# On each VM, warehouse first: copy the release bundle (deploy/: compose files,
# nginx.conf, deploy.sh) over SSH through Identity-Aware Proxy (no public SSH port,
# OS Login, no key to manage), then run deploy/deploy.sh as root, which replaces the
# containers one service at a time. Finally the smoke test checks the whole chain
# through the public HTTPS URL.
#
# If the delivery or the smoke test fails, the version the VMs were running is
# deployed again (its images are still in the registry) and the script exits non-zero:
# the environment is left working, and the pipeline is red.
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
. tools/cloud/lib.sh
load_target
require_gcloud

VERSION="${1:-$(git rev-parse --short=12 HEAD)}"

# Only what the VMs need, not the target file.
BUNDLE="$(mktemp -d)"
trap 'rm -rf "$BUNDLE"' EXIT
cp -r deploy/edge deploy/warehouse deploy/deploy.sh "$BUNDLE/"

# The host key of a new VM is unknown, and nobody is there to accept it (the CD job,
# or PuTTY on Windows, would wait forever). The connection goes through IAP, which
# authenticates and routes to this exact VM, so the host key adds nothing here.
SSH_FLAGS=(--project "$PROJECT_ID" --zone "$ZONE" --tunnel-through-iap --quiet --strict-host-key-checking=no)

ssh_vm() {
    gcloud compute ssh "$1" "${SSH_FLAGS[@]}" --command "$2" </dev/null
}

# What a VM serves right now, written by deploy.sh at the end of a delivery. Empty
# before the first one, so there is nothing to roll back to.
running_version() {
    ssh_vm "$1" "cat /opt/labpad/current-version 2>/dev/null" | tr -d '\r' | tail -1
}

# A fresh VM needs a moment before IAP SSH and OS Login accept it. The bundle is
# staged in the home of whoever deploys (a developer, or the CD service account):
# a shared /tmp folder would belong to the first one and refuse the others.
prepare_bundle_folder() {
    local vm="$1"
    for _ in $(seq 1 20); do
        ssh_vm "$vm" "rm -rf ~/labpad-release && mkdir -p ~/labpad-release" && return 0
        echo "  $vm does not accept SSH yet, retrying..."
        sleep 15
    done
    echo "Could not reach $vm over IAP SSH"
    return 1
}

deploy_role() {
    local role="$1" version="$2" vm="$NAME-$1"
    echo "Deploying $version to $vm"
    prepare_bundle_folder "$vm" || return 1
    gcloud compute scp --recurse "$BUNDLE"/* "$vm:labpad-release/" "${SSH_FLAGS[@]}" </dev/null || return 1
    ssh_vm "$vm" "sudo rm -rf /opt/labpad/release && sudo mkdir -p /opt/labpad && sudo cp -r ~/labpad-release /opt/labpad/release && sudo bash /opt/labpad/release/deploy.sh $version"
}

# The nodes first: the proxy of the new version must find them already running.
release() {
    local version="$1"
    deploy_role warehouse "$version" || return 1
    deploy_role edge "$version" || return 1
    bash tools/cloud/smoke-test.sh "$URL"
}

URL="${PUBLIC_URL:-$(gcloud run services describe "$NAME-gateway" --project "$PROJECT_ID" --region "$REGION" --format 'value(status.url)')}"
PREVIOUS_VERSION="$(running_version "$NAME-edge" || true)"

if release "$VERSION"; then
    echo "Deployed $VERSION: $URL"
    exit 0
fi

echo "The delivery of $VERSION failed"
if [ -z "$PREVIOUS_VERSION" ] || [ "$PREVIOUS_VERSION" = "$VERSION" ]; then
    echo "No earlier version to roll back to: the environment needs a look"
    exit 1
fi

# The bundle is the one of this commit; only the images go back to the old version.
echo "Rolling back to $PREVIOUS_VERSION"
if release "$PREVIOUS_VERSION"; then
    echo "Rolled back to $PREVIOUS_VERSION: $URL is working, $VERSION was not delivered"
else
    echo "The rollback to $PREVIOUS_VERSION failed too: the environment needs a look"
fi
exit 1
