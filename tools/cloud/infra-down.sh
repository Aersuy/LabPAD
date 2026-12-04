#!/usr/bin/env bash
# Removes the whole Google Cloud environment (VMs, database, cache, registry, gateway),
# so it stops consuming credits. The code and the Terraform files can create it again.
#
#   bash tools/cloud/infra-down.sh
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
. deploy/gcp-target.env
terraform -chdir=infra/terraform destroy -input=false -auto-approve -var "project_id=$PROJECT_ID"
