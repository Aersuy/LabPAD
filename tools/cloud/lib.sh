#!/usr/bin/env bash
# Sourced by the scripts under tools/cloud/, from the repository root.
# The target (project, region, zone, registry, public URL, CD identity) comes from
# deploy/gcp-target.env, written by infra-up.sh from the Terraform outputs and
# committed: none of it is secret, and the CD job reads the same file.

load_target() {
    if [ -f deploy/gcp-target.env ]; then
        # shellcheck disable=SC1091
        . deploy/gcp-target.env
    fi
    NAME="${NAME:-labpad}"
    REGION="${REGION:-us-central1}"
    ZONE="${ZONE:-us-central1-a}"
    [ -n "${PROJECT_ID:-}" ] || { echo "PROJECT_ID is not set (deploy/gcp-target.env): run tools/cloud/infra-up.sh first"; exit 1; }
    REGISTRY="${REGION}-docker.pkg.dev/${PROJECT_ID}/${NAME}"
    export NAME REGION ZONE PROJECT_ID REGISTRY
}

require_gcloud() {
    # A shell opened before the Cloud SDK was installed does not have it on PATH yet:
    # look in the default per-user install folder on Windows.
    if ! command -v gcloud >/dev/null && [ -n "${LOCALAPPDATA:-}" ]; then
        local sdk
        sdk="$(cygpath -u "$LOCALAPPDATA" 2>/dev/null)/Google/Cloud SDK/google-cloud-sdk/bin"
        [ -d "$sdk" ] && PATH="$sdk:$PATH"
    fi
    command -v gcloud >/dev/null || { echo "'gcloud' (Google Cloud CLI) was not found, install it and run again"; exit 1; }
    gcloud auth list --filter=status:ACTIVE --format="value(account)" | grep -q . \
        || { echo "gcloud is not authenticated (gcloud auth login)"; exit 1; }
}
