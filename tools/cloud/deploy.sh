#!/usr/bin/env bash
# Deploys one version (images already in ECR, see build-images.sh) to the EC2 instances.
# Used by the CD job and by hand:
#
#   bash tools/cloud/deploy.sh [version]      (default: the current commit)
#
# 1. uploads the release bundle (deploy/: compose files, nginx.conf, deploy.sh) to S3,
# 2. on each instance, warehouse first, runs deploy/deploy.sh through SSM Run Command
#    (no SSH, no open port: the SSM agent pulls the command),
# 3. checks the whole chain through the public HTTPS URL.
# It needs no Terraform state: the bucket and the instances are found by name and tag.
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
. tools/cloud/lib.sh
load_target
require_aws

VERSION="${1:-$(git rev-parse --short=12 HEAD)}"
BUCKET="$(parameter deploy-bucket)"
PREFIX="releases/$VERSION"

echo "Uploading the release bundle to s3://$BUCKET/$PREFIX/"
aws s3 sync deploy/ "s3://$BUCKET/$PREFIX/" --delete --exclude "aws-target.env" --only-show-errors

instance_of() {
    aws ec2 describe-instances \
        --filters "Name=tag:Project,Values=$PROJECT" "Name=tag:Role,Values=$1" "Name=instance-state-name,Values=running" \
        --query "Reservations[0].Instances[0].InstanceId" --output text
}

# {"commands": [...]} for AWS-RunShellScript, without depending on jq or python.
json_commands() {
    local out="" line
    for line in "$@"; do
        line=${line//\\/\\\\}
        line=${line//\"/\\\"}
        out+="${out:+,}\"$line\""
    done
    printf '{"commands":[%s]}' "$out"
}

deploy_role() {
    local role="$1" instance
    instance="$(instance_of "$role")"
    [ -n "$instance" ] && [ "$instance" != "None" ] || { echo "No running $role instance (terraform apply?)"; exit 1; }
    echo "Deploying $VERSION to $role ($instance)"

    # The commands that run on the instance: wait for cloud-init, fetch the bundle, deploy.
    local commands
    commands=$(json_commands         'for i in $(seq 1 60); do [ -f /opt/labpad/bootstrapped ] && break; sleep 5; done'         '[ -f /opt/labpad/bootstrapped ] || { echo "cloud-init did not finish"; exit 1; }'         'rm -rf /opt/labpad/release && mkdir -p /opt/labpad/release'         "aws s3 cp --recursive --only-show-errors s3://$BUCKET/$PREFIX/ /opt/labpad/release/ --region $AWS_REGION"         "bash /opt/labpad/release/deploy.sh $VERSION")

    # A fresh instance needs a minute before its SSM agent is registered.
    local command_id=""
    for _ in $(seq 1 30); do
        command_id=$(aws ssm send-command --instance-ids "$instance" \
            --document-name AWS-RunShellScript --comment "labpad $role $VERSION" \
            --timeout-seconds 900 --parameters "$commands" \
            --query Command.CommandId --output text 2>/dev/null) && break
        echo "  SSM agent of $instance not ready yet, retrying..."
        sleep 10
    done
    [ -n "$command_id" ] || { echo "Could not send the deploy command to $instance"; exit 1; }

    local status="Pending"
    while [ "$status" = "Pending" ] || [ "$status" = "InProgress" ] || [ "$status" = "Delayed" ]; do
        sleep 5
        status=$(aws ssm get-command-invocation --command-id "$command_id" --instance-id "$instance" \
            --query Status --output text 2>/dev/null || echo Pending)
    done
    aws ssm get-command-invocation --command-id "$command_id" --instance-id "$instance" \
        --query StandardOutputContent --output text
    if [ "$status" != "Success" ]; then
        echo "--- stderr ---"
        aws ssm get-command-invocation --command-id "$command_id" --instance-id "$instance" \
            --query StandardErrorContent --output text
        echo "Deployment to $role ended with status $status"
        exit 1
    fi
}

# The nodes first: the proxy of the new version must find them already running.
deploy_role warehouse
deploy_role edge

URL="$(parameter public-url)"
echo "Smoke test through $URL"
for _ in $(seq 1 20); do
    if curl -fs --max-time 5 "$URL/health" | grep -q '"status":"ok"'; then
        echo "Deployed $VERSION: $URL"
        exit 0
    fi
    sleep 3
done
echo "The system did not answer through $URL/health"
exit 1
