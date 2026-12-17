# ElectroCo mock server (API v1)

Mock of the ElectroCo electricity biller for PayLink. REST/JSON, in-memory, no database.
Amounts are in **EGP (pounds)** for v1. Port comes from `PORT` (default 8080 in Docker).

## Run

```bash
# locally
cd ElectroCo.Mock && PORT=8081 dotnet run

# docker (build context = this folder)
docker build -t electroco-mock .
docker run --rm -p 8081:8080 electroco-mock

# tests
dotnet test ElectroCo.Mock.Tests
```

Compose snippet (see also `../README.md`; the runtime image has no curl, so no container healthcheck):

```yaml
  electroco:
    build: ./mocks/ElectroCo
    environment:
      PORT: 8080
      ELECTROCO_DELAY_MS: 200
    ports:
      - "8081:8080"
```

## Endpoints

| Endpoint | Purpose |
|---|---|
| `GET /api/v1/bills/{meterNumber}` | Inquiry |
| `POST /api/v1/payments` | Pay (idempotent on `reference`) |
| `GET /api/v1/payments/{reference}` | Status query (used by the Unknown re-query) |
| `GET /api/v1/settlement?date=yyyy-MM-dd` | Settlement CSV (UTC day; default today) |
| `GET /health` | Health check (not affected by mode) |
| `GET /admin/config`, `POST /admin/config` | Read / change behaviour at runtime |
| `POST /admin/reset` | Delete all recorded payments |

Seed meters: `12345678` Sara Ahmed 350.00 · `23456789` Mona Ali 1200.50 · `34567890` Omar Samir 75.25 · `45678901` Laila Mostafa 0.00 (nothing due). Meter numbers are exactly 8 digits.

### Payment

Request: `{ "reference": "PL-1", "meterNumber": "12345678", "amount": 350.00 }`

| Case | Result |
|---|---|
| OK | 200 `{ "status": "PAID", "electroCoReference": "EC-...", "paidAt": "..." }` |
| Amount <= 0 or more than 2 decimals | 200 `{ "status": "REFUSED", "errorCode": "INVALID_AMOUNT" }` |
| Meter not found | 200 `{ "status": "REFUSED", "errorCode": "METER_NOT_FOUND" }` |
| Same `reference` again, same content | 200, same result, recorded once |
| Same `reference`, different meter/amount | 409 `REFERENCE_CONFLICT` |
| Missing reference/amount, bad meter format | 400 `INVALID_REQUEST` / `INVALID_METER_NUMBER` |

Refused payments are not recorded. Errors use `{ "errorCode": "...", "message": "..." }`.

## Behaviour settings

Set with env vars at start-up, or with `POST /admin/config` (only the fields you send change):

| Setting | Env var | Default | Meaning |
|---|---|---|---|
| `mode` | `ELECTROCO_MODE` | `Normal` | `Normal`, `Fail` (payments REFUSED with `errorCode`, other calls 422), `Down` (503 on every /api/v1 call) |
| `delayMs` | `ELECTROCO_DELAY_MS` | `200` | Delay before answering, 0..60000 |
| `errorCode` | `ELECTROCO_ERROR_CODE` | `BILLER_REJECTED` | Code returned in Fail mode |
| `recordPaymentOnTimeout` | `ELECTROCO_RECORD_ON_TIMEOUT` | `true` | See below |

`recordPaymentOnTimeout` (only matters when `delayMs` > 0):
- `true`: ElectroCo records the payment first, then answers slowly. If PayLink times out, a later status query finds `PAID` (the re-query confirms it).
- `false`: ElectroCo is slow first. If PayLink gives up during the delay, nothing is recorded; a later status query returns 404 and reconciliation will not find it.

## Hard case #2 (ElectroCo takes 12 s)

```bash
# slow ElectroCo; PayLink times out after 10 s
curl -X POST localhost:8081/admin/config -H 'Content-Type: application/json' \
     -d '{"delayMs":12000,"recordPaymentOnTimeout":true}'
# ... PayLink pays, times out, payment becomes Unknown ...
curl -X POST localhost:8081/admin/config -H 'Content-Type: application/json' -d '{"delayMs":0}'
curl localhost:8081/api/v1/payments/PL-1        # 200 PAID  (use false to get 404)
```

## Notes and assumptions

- Seed bills are static: paying does not reduce `amountDue`, so load tests can reuse meters.
- The settlement file uses UTC days; adapt in the Reconciliation job if you decide on Cairo time.
- v1 code lives only in `Controllers/ElectroCoController.cs` (+ DTOs). ElectroCo v2 (new field names, piasters, signing) should be added beside it as a new controller under `/api/v2`, not by editing v1. These DTOs are separate from PayLink's own DTOs: the ElectroCoAdapter does the mapping.

## API v2 (the Phase 2 change)

`api/v2` runs beside v1 and shares its data. New field names (snake_case), amounts in **piasters**, and **every request is signed**.

| Endpoint | Purpose |
|---|---|
| `GET /api/v2/meters/{meter_no}/bill` | Inquiry: `meter_no`, `holder_name`, `amount_due_piasters`, `currency`, `bill_ref` |
| `POST /api/v2/transactions` | Pay: `{ "client_ref", "meter_no", "amount_piasters" } -> { "result": "SUCCESS" or "DECLINED", "tx_id", "processed_at", "reason_code", "reason" }` (idempotent on `client_ref`) |
| `GET /api/v2/transactions/{client_ref}` | Status (404 `TX_UNKNOWN` if not recorded) |
| `GET /api/v2/settlement?date=yyyy-MM-dd` | CSV: `client_ref,tx_id,meter_no,amount_piasters,processed_at` |

Signing: send `X-Timestamp` (Unix seconds) and `X-Signature` = lowercase hex of `HMAC-SHA256(key, "{timestamp}\n{METHOD}\n{path and query as sent}\n{body}")`. A wrong, missing or older than 5 minutes signature gives 401 `INVALID_SIGNATURE`. The key is `ELECTROCO_SIGNING_KEY` (development default: `electroco-dev-signing-key`). `/health` and `/admin/*` are not signed.
