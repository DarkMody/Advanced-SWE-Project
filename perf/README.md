# Performance test

Target (brief, section 3.4): **100 payments per second sustained for 1 minute** against the mock billers, with
zero double charges and zero negative balances.

## Run

```bash
cp .env.example .env            # once
docker compose up -d --build --wait
docker compose --profile perf run --rm k6
```

Results: printed at the end, and the full k6 summary is written to `perf/results/summary.json`
(this folder is git-ignored; copy the numbers into the final report).

Change the load with env vars (`.env` or inline): `PERF_RATE` (default 100), `PERF_DURATION` (default `1m`),
`PERF_CUSTOMERS` (default 1500).

## What is measured and what passes

| Check | Threshold |
|---|---|
| Arrival rate reached (no dropped iterations) | `dropped_iterations count == 0` |
| `POST /api/v1/payments` latency | p95 < 1500 ms, p99 < 3000 ms |
| HTTP errors on payments | < 1 % |
| Payments that end `Completed` | > 99 % |
| Repeated request (same `Idempotency-Key`, every 50th payment) returns the original payment | 100 % |
| Negative wallet balances after the run | 0 |
| Wallets that spent a non-whole number of payments (double charge) | 0 |
| Money still on hold after the run | 0 |

Why 1500 customers: the velocity rule blocks an account after more than 5 payments in 60 seconds. 100 per second for
60 seconds is 6000 payments; spread over 1500 customers that is 4 each.

## Notes for the report

- Run it on the machine that hosts the deployment (it is the one the pipeline deploys to) and write down the CPU and RAM.
- ElectroCo answers after 200 ms (its default), so at 100 payments per second about 20 calls are in flight at once.
- The API and the notifications worker are separate containers, so the run also exercises Redis: after the test
  `docker compose exec redis redis-cli XLEN paylink.payment-events` shows how many events were published, and
  `XINFO GROUPS paylink.payment-events` shows `lag 0` when the worker has caught up.
