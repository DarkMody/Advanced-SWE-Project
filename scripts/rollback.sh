#!/usr/bin/env bash
# Manual rollback to the version that was running before the current one.
#   scripts/rollback.sh              go back to .deploy/previous
#   scripts/rollback.sh <tag>        go back to a specific image tag (docker images paylink/api)
# Database note: migrations only add things (CREATE ... IF NOT EXISTS, new indexes), so the previous version still
# works on the current schema. A migration that removes or renames something needs its own plan before it is merged.
set -euo pipefail
cd "$(dirname "$0")/.."

STATE_DIR=".deploy"
TARGET="${1:-$(cat "$STATE_DIR/previous" 2>/dev/null || true)}"
CURRENT="$(cat "$STATE_DIR/current" 2>/dev/null || true)"

if [ -z "$TARGET" ]; then
  echo "No previous version recorded in $STATE_DIR/previous. Pass an image tag: scripts/rollback.sh <tag>" >&2
  exit 1
fi
if ! docker image inspect "paylink/api:${TARGET}" >/dev/null 2>&1; then
  echo "Image paylink/api:${TARGET} does not exist on this machine." >&2
  docker images "paylink/api" --format '  available: {{.Tag}} ({{.CreatedSince}})' >&2 || true
  exit 1
fi

echo "==> Rolling back ${CURRENT:-unknown} -> ${TARGET}"
export PAYLINK_TAG="$TARGET"
docker compose up -d --no-build --remove-orphans --wait --wait-timeout 180
scripts/healthcheck.sh

[ -n "$CURRENT" ] && echo "$CURRENT" > "$STATE_DIR/previous"
echo "$TARGET" > "$STATE_DIR/current"
echo "==> Now running ${TARGET}."
