#!/usr/bin/env bash
# Prints the URL to paste in claude.ai > Settings > Connectors > Add custom connector.
# It contains the access token: keep it private.
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
. tools/cloud/lib.sh
load_target
require_gcloud
TOKEN="$(gcloud secrets versions access latest --project "$PROJECT_ID" --secret "$NAME-mcp-token")"
echo "${PUBLIC_URL}/mcp/${TOKEN}"
