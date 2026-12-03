#!/usr/bin/env bash
# Creates (or updates) the whole AWS environment with Terraform, then records the
# deploy target for the CD job:
#
#   bash tools/cloud/infra-up.sh
#
# The first run takes ~10 minutes (RDS and ElastiCache are the slow ones).
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
. tools/cloud/lib.sh
command -v terraform >/dev/null || { echo "'terraform' was not found, install it and run again"; exit 1; }
require_aws

terraform -chdir=infra/terraform init -input=false
terraform -chdir=infra/terraform apply -input=false -auto-approve
bash tools/cloud/target.sh

cat <<'MSG'

The environment exists. Next:
  - commit deploy/aws-target.env and push: the CD job builds, pushes and deploys, or
  - deploy from this machine:  bash tools/cloud/build-images.sh && bash tools/cloud/deploy.sh
  - Claude connector URL:      bash tools/cloud/mcp-url.sh
MSG
