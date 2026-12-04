#!/usr/bin/env bash
# Creates (or updates) the whole Google Cloud environment with Terraform, then records
# the deploy target for the scripts and the CD job (deploy/gcp-target.env):
#
#   bash tools/cloud/infra-up.sh <project-id>      (later runs: no argument needed)
#
# The first run takes ~15 minutes (Cloud SQL and Memorystore are the slow ones).
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
. tools/cloud/lib.sh
command -v terraform >/dev/null || { echo "'terraform' was not found, install it and run again"; exit 1; }
require_gcloud

if [ -n "${1:-}" ]; then
    PROJECT_ID="$1"
elif [ -f deploy/gcp-target.env ]; then
    . deploy/gcp-target.env
fi
[ -n "${PROJECT_ID:-}" ] || { echo "usage: infra-up.sh <project-id>"; exit 1; }

terraform -chdir=infra/terraform init -input=false
terraform -chdir=infra/terraform apply -input=false -auto-approve -var "project_id=$PROJECT_ID"

out() { terraform -chdir=infra/terraform output -raw "$1"; }
cat > deploy/gcp-target.env <<ENV
# Written by tools/cloud/infra-up.sh from the Terraform outputs. Not secret.
NAME=labpad
PROJECT_ID=$(out project_id)
REGION=$(out region)
ZONE=$(out zone)
PUBLIC_URL=$(out public_url)
WIF_PROVIDER=$(out workload_identity_provider)
DEPLOY_SERVICE_ACCOUNT=$(out deploy_service_account)
ENV
cat deploy/gcp-target.env

cat <<'MSG'

The environment exists. Next:
  - commit deploy/gcp-target.env and push: the CD job builds, pushes and deploys, or
  - deploy from this machine:  bash tools/cloud/build-images.sh && bash tools/cloud/deploy.sh
  - Claude connector URL:      bash tools/cloud/mcp-url.sh
MSG
