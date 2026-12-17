# PayLink

Bill-payment and wallet backend (C# / .NET 10, PostgreSQL, Redis).

## Run (two commands)

```bash
cp .env.example .env
docker compose up --build
```

Check: `scripts/healthcheck.sh` (or `curl http://localhost:8080/health` and `/health/db`). Swagger (Development): `/swagger`.
End-to-end check of a running stack: `scripts/smoke-test.sh` (needs `curl` and `jq`).

| Container | Role | Port |
|---|---|---|
| `api` | REST API, payment flow, publishes payment events | 8080 |
| `notifications-worker` | Reads events from Redis, sends SMS/push, retries | 8084 |
| `db` | PostgreSQL 16 | 5432 |
| `redis` | Message broker (Redis Streams) | 6379 |
| `electroco`, `aquaco`, `topupnet` | Mock billers (see `mocks/README.md`) | 8081, 8082, 8083 |

## Pipeline and deployment

- Every push: build, lint (`dotnet format`), unit and integration tests, coverage report with a 70% gate, mock biller tests, images, compose start, health check, smoke test (`.github/workflows/ci.yml`).
- On `main`: the `deploy` job runs on a self-hosted runner (label `paylink-deploy`) and executes `scripts/deploy.sh`: build images tagged with the commit, start the stack, health check, automatic return to the previous version if the check fails.
- Rollback by hand: `scripts/rollback.sh` (previous version) or `scripts/rollback.sh <tag>`, or the "Rollback local deployment" workflow.
- Runner setup: install a GitHub self-hosted runner on the deployment machine with Docker, `curl` and `jq`, and add the label `paylink-deploy`.

## Performance test

`docker compose --profile perf run --rm k6` runs 100 payments/s for 1 minute. See `perf/README.md`.

## Hard case 5 (SMS provider down)

```bash
curl -X POST localhost:8084/api/admin/notifications/sms-provider \
  -H 'X-User-Role: Admin' -H 'Content-Type: application/json' -d '{"down": true}'
# pay a bill: the payment completes, the push is sent, the SMS is retried after 30 s, 2 min, 10 min, then Undelivered
curl localhost:8084/api/admin/notifications/payments/<paymentId> -H 'X-User-Role: Admin'
```

## Documentation

`docs/` holds the requirements, design diagrams (`docs/design/`), ADRs (`docs/architecture/`), pattern notes (`docs/patterns/`), the prompt log, the deployment comparison and the Member 4 notes (`docs/member-4-devops-fees-notifications.md`).
