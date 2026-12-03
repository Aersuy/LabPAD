#!/usr/bin/env bash
# Removes the whole AWS environment (instances, database, cache, registry, API), so it
# stops costing anything. The code and the Terraform files can create it again.
#
#   bash tools/cloud/infra-down.sh
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
terraform -chdir=infra/terraform destroy -input=false -auto-approve
