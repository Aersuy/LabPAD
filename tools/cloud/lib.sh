#!/usr/bin/env bash
# Sourced by the scripts under tools/cloud/, from the repository root.
# Region and project come from deploy/aws-target.env (written by target.sh after
# terraform apply, committed, read by the CD job too), unless already set.

load_target() {
    if [ -f deploy/aws-target.env ]; then
        # shellcheck disable=SC1091
        . deploy/aws-target.env
    fi
    AWS_REGION="${AWS_REGION:-eu-central-1}"
    PROJECT="${PROJECT:-labpad}"
    export AWS_REGION AWS_DEFAULT_REGION="$AWS_REGION" PROJECT
}

require_aws() {
    command -v aws >/dev/null || { echo "'aws' (AWS CLI v2) was not found, install it and run again"; exit 1; }
    aws sts get-caller-identity --query Account --output text >/dev/null \
        || { echo "AWS credentials are not configured (aws configure, or AWS_PROFILE)"; exit 1; }
}

account_id() { aws sts get-caller-identity --query Account --output text; }

registry() { echo "$(account_id).dkr.ecr.${AWS_REGION}.amazonaws.com"; }

parameter() {
    aws ssm get-parameter --name "/${PROJECT}/$1" --query Parameter.Value --output text
}
