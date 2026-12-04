#!/usr/bin/env bash
# Deploys one version (images already in Artifact Registry, see build-images.sh) to
# the two VMs. Used by the CD job and by hand:
#
#   bash tools/cloud/deploy.sh [version]      (default: the current commit)
#
# On each VM, warehouse first: copy the release bundle (deploy/: compose files,
# nginx.conf, deploy.sh) over SSH through Identity-Aware Proxy (no public SSH port,
# OS Login, no key to manage), then run deploy/deploy.sh as root. Finally the whole
# chain is checked through the public HTTPS URL.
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

deploy_role() {
    local role="$1" vm="$NAME-$1"
    echo "Deploying $VERSION to $vm"
    # A fresh VM needs a moment before IAP SSH and OS Login accept it. The bundle is
    # staged in the home of whoever deploys (a developer, or the CD service account):
    # a shared /tmp folder would belong to the first one and refuse the others.
    local ready=""
    for _ in $(seq 1 20); do
        if ssh_vm "$vm" "rm -rf ~/labpad-release && mkdir -p ~/labpad-release"; then
            ready=yes
            break
        fi
        echo "  $vm does not accept SSH yet, retrying..."
        sleep 15
    done
    [ -n "$ready" ] || { echo "Could not reach $vm over IAP SSH"; exit 1; }

    gcloud compute scp --recurse "$BUNDLE"/* "$vm:labpad-release/" "${SSH_FLAGS[@]}" </dev/null
    ssh_vm "$vm" "sudo rm -rf /opt/labpad/release && sudo mkdir -p /opt/labpad && sudo cp -r ~/labpad-release /opt/labpad/release && sudo bash /opt/labpad/release/deploy.sh $VERSION"
}

# The nodes first: the proxy of the new version must find them already running.
deploy_role warehouse
deploy_role edge

URL="${PUBLIC_URL:-$(gcloud run services describe "$NAME-gateway" --project "$PROJECT_ID" --region "$REGION" --format 'value(status.url)')}"
echo "Smoke test through $URL"
for _ in $(seq 1 20); do
    if curl -fs --max-time 10 "$URL/health" | grep -q '"status":"ok"'; then
        echo "Deployed $VERSION: $URL"
        exit 0
    fi
    sleep 3
done
echo "The system did not answer through $URL/health"
exit 1
