#!/usr/bin/env bash
# Keeps the evidence of part 4 in the repository, next to the measurements of part 3:
#
#   bash tools/cloud/collect-evidence.sh
#
# It writes doc/results/cloud-<timestamp>/:
#   README.md                   the index of the folder, with the smoke test verdict
#   commit.txt                  what was checked: commit, version, public URL
#   ci-cd-runs.json             every run of the pipeline, as GitHub reports it
#   ci-cd-latest-run-jobs.json  jobs and steps of the newest run, with their verdict
#   smoke-test.txt              the smoke test through the public HTTPS URL, as it ran
#
# The GitHub API is read without a token (the repository is public), so the two JSON
# files are GitHub's own record of the pipeline, not a retelling of it. The exit code
# is the smoke test's: a failed check is saved as well, and reported.
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
. tools/cloud/lib.sh
load_target
[ -n "${PUBLIC_URL:-}" ] || { echo "deploy/gcp-target.env has no PUBLIC_URL: run tools/cloud/infra-up.sh first"; exit 1; }

OUT="doc/results/cloud-$(date -u '+%Y%m%d-%H%M%S')"

repo_slug() {
    git remote get-url origin | sed -E 's#.*github\.com[:/]##; s#\.git$##'
}

fetch() {
    local path="$1" file="$2"
    echo "  $file"
    curl -sS --max-time 30 -H "Accept: application/vnd.github+json" \
        "https://api.github.com/repos/$(repo_slug)$path" -o "$OUT/$file"
}

newest_run_id() {
    grep -m1 -o '"id": [0-9]*' "$OUT/ci-cd-runs.json" | grep -o '[0-9]*'
}

write_commit_file() {
    {
        echo "commit:  $(git rev-parse HEAD)"
        echo "branch:  $(git rev-parse --abbrev-ref HEAD)"
        echo "version: $(git rev-parse --short=12 HEAD)"
        echo "url:     $PUBLIC_URL"
        echo "date:    $(date -u '+%Y-%m-%dT%H:%M:%SZ')"
    } > "$OUT/commit.txt"
}

# In Romanian, like the rest of doc/.
write_index() {
    local verdict="$1"
    cat > "$OUT/README.md" <<MD
# Dovezi partea 4 - versiunea $(git rev-parse --short=12 HEAD)

Generate cu \`bash tools/cloud/collect-evidence.sh\` la $(date -u '+%Y-%m-%d %H:%M:%SZ').

| Fisier | Continut |
| --- | --- |
| \`commit.txt\` | commit-ul, versiunea si URL-ul public verificat |
| \`ci-cd-runs.json\` | toate rularile pipeline-ului \`ci-cd\`, asa cum le raporteaza GitHub |
| \`ci-cd-latest-run-jobs.json\` | job-urile si pasii ultimei rulari, cu verdictul fiecaruia |
| \`smoke-test.txt\` | smoke test-ul prin URL-ul HTTPS public: **$verdict** |
MD
}

mkdir -p "$OUT"
echo "Evidence of part 4 in $OUT"
write_commit_file
fetch "/actions/workflows/ci-cd.yml/runs?per_page=20" ci-cd-runs.json
fetch "/actions/runs/$(newest_run_id)/jobs" ci-cd-latest-run-jobs.json

SMOKE_STATUS=0
bash tools/cloud/smoke-test.sh "$PUBLIC_URL" | tee "$OUT/smoke-test.txt" || SMOKE_STATUS=$?
[ "$SMOKE_STATUS" -eq 0 ] && write_index "trecut" || write_index "picat"
echo "Saved in $OUT: commit it, so the evidence stays with the code"
exit "$SMOKE_STATUS"
