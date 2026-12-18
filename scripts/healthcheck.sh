#!/usr/bin/env bash
# Waits until the whole PayLink stack answers. Used by deploy.sh, rollback.sh and the pipeline.
#   scripts/healthcheck.sh            (defaults to the local ports of docker-compose.yml)
#   TIMEOUT=120 API_URL=http://host:8080 scripts/healthcheck.sh
set -uo pipefail

API_URL="${API_URL:-http://localhost:${API_PORT:-8080}}"
WORKER_URL="${WORKER_URL:-http://localhost:${NOTIFICATIONS_PORT:-8084}}"
RECON_URL="${RECON_URL:-http://localhost:${RECONCILIATION_PORT:-8085}}"
ELECTROCO_URL="${ELECTROCO_URL:-http://localhost:${ELECTROCO_PORT:-8081}}"
AQUACO_URL="${AQUACO_URL:-http://localhost:${AQUACO_PORT:-8082}}"
TOPUPNET_URL="${TOPUPNET_URL:-http://localhost:${TOPUPNET_PORT:-8083}}"
TIMEOUT="${TIMEOUT:-90}"

checks=(
  "api liveness|${API_URL}/health"
  "api database|${API_URL}/health/db"
  "notifications worker|${WORKER_URL}/health"
  "reconciliation worker|${RECON_URL}/health"
  "ElectroCo mock|${ELECTROCO_URL}/health"
  "AquaCo mock|${AQUACO_URL}/health"
  "TopUpNet mock|${TOPUPNET_URL}/health"
)

deadline=$((SECONDS + TIMEOUT))
failed=1
while [ "$SECONDS" -lt "$deadline" ]; do
  failed=0
  for check in "${checks[@]}"; do
    url="${check#*|}"
    if ! curl -fsS --max-time 3 -o /dev/null "$url" 2>/dev/null; then
      failed=1
      break
    fi
  done
  [ "$failed" -eq 0 ] && break
  sleep 2
done

echo "Health check results:"
status=0
for check in "${checks[@]}"; do
  name="${check%|*}"
  url="${check#*|}"
  if curl -fsS --max-time 3 -o /dev/null "$url" 2>/dev/null; then
    printf '  OK    %s\\n' "$name"
  else
    printf '  FAIL  %s (%s)\\n' "$name" "$url"
    status=1
  fi
done

if [ "$status" -eq 0 ]; then
  echo "All services are healthy."
else
  echo "Health check failed after ${TIMEOUT}s." >&2
fi
exit "$status"
