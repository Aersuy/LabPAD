#!/usr/bin/env bash
# Prints the URL to paste in claude.ai > Settings > Connectors > Add custom connector.
# It contains the access token: keep it private.
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
. tools/cloud/lib.sh
load_target
require_aws
echo "$(parameter public-url)/mcp/$(aws ssm get-parameter --name "/$PROJECT/mcp-token" --with-decryption --query Parameter.Value --output text)"
