#!/usr/bin/env bash
# Local deployment: build the images for this commit, start the stack, check its health, and go back to the
# previous version if the check fails. Run by the "deploy" job of the pipeline (self-hosted runner) on main,
# or by hand on a team laptop:  scripts/deploy.sh
set -euo pipefail
cd "$(dirname "$0")/.."

[ -f .env ] || cp .env.example .env

TAG="${PAYLINK_TAG:-$(git rev-parse --short=12 HEAD 2>/dev/null || date +%Y%m%d%H%M%S)}"
STATE_DIR=".deploy"
mkdir -p "$STATE_DIR"
PREVIOUS="$(cat "$STATE_DIR/current" 2>/dev/null || true)"

echo "==> Deploying PayLink version ${TAG} (running now: ${PREVIOUS:-nothing})"
export PAYLINK_TAG="$TAG"

echo "==> Building images"
docker compose build

echo "==> Starting the stack"
if docker compose up -d --remove-orphans --wait --wait-timeout 180 && scripts/healthcheck.sh; then
  if [ -n "$PREVIOUS" ] && [ "$PREVIOUS" != "$TAG" ]; then
    echo "$PREVIOUS" > "$STATE_DIR/previous"
  fi
  echo "$TAG" > "$STATE_DIR/current"
  echo "==> Deployed ${TAG}. Rollback target: $(cat "$STATE_DIR/previous" 2>/dev/null || echo none)"
  exit 0
fi

echo "==> Deployment of ${TAG} FAILED" >&2
docker compose ps || true
docker compose logs --tail=60 api notifications-worker reconciliation-worker || true

if [ -n "$PREVIOUS" ] && [ "$PREVIOUS" != "$TAG" ]; then
  echo "==> Rolling back to ${PREVIOUS}" >&2
  export PAYLINK_TAG="$PREVIOUS"
  docker compose up -d --no-build --remove-orphans --wait --wait-timeout 180
  scripts/healthcheck.sh
  echo "==> Rolled back to ${PREVIOUS}. The pipeline stays red so that the problem is fixed." >&2
else
  echo "==> No previous version to go back to." >&2
fi
exit 1
