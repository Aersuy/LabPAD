#!/usr/bin/env bash
# Writes deploy/aws-target.env from the Terraform outputs: the region and the role the
# GitHub Actions CD job assumes (OIDC). Neither is a secret, so the file is committed;
# that way the pipeline needs no repository secret at all.
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
cat > deploy/aws-target.env <<ENV
# Written by tools/cloud/target.sh from the Terraform outputs. Not secret.
PROJECT=labpad
AWS_REGION=$(terraform -chdir=infra/terraform output -raw region)
AWS_ROLE_ARN=$(terraform -chdir=infra/terraform output -raw github_deploy_role_arn)
ENV
cat deploy/aws-target.env
