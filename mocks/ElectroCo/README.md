# ElectroCo mock server (API v1)

Mock of the ElectroCo electricity biller for PayLink. REST/JSON, in-memory, no database.
Amounts are in **EGP (pounds)** for v1. Port comes from `PORT` (default 8080 in Docker).

## Run

```bash
cd ElectroCo.Mock && PORT=8081 dotnet run
docker build -t electroco-mock .
docker run --rm -p 8081:8080 electroco-mock
dotnet test ElectroCo.Mock.Tests
```

Compose snippet:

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
| `GET /api/v1/payments/{reference}` | Status query |
| `GET /api/v1/settlement?date=yyyy-MM-dd` | Settlement CSV (UTC day; default today) |
| `GET /health` | Health check |
| `GET /admin/config`, `POST /admin/config` | Read / change behaviour |
| `POST /admin/reset` | Delete all recorded payments |

Seed meters: `12345678` Sara Ahmed 350.00 · `23456789` Mona Ali 1200.50 · `34567890` Omar Samir 75.25 · `45678901` Laila Mostafa 0.00. Meter numbers are exactly 8 digits.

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

## Behaviour settings

| Setting | Env var | Default | Meaning |
|---|---|---|---|
| `mode` | `ELECTROCO_MODE` | `Normal` | `Normal`, `Fail`, `Down` |
| `delayMs` | `ELECTROCO_DELAY_MS` | `200` | Delay before answering, 0..60000 |
| `errorCode` | `ELECTROCO_ERROR_CODE` | `BILLER_REJECTED` | Code returned in Fail mode |
| `recordPaymentOnTimeout` | `ELECTROCO_RECORD_ON_TIMEOUT` | `true` | Record first then delay, or delay first then record |

## Hard case #2

```bash
curl -X POST localhost:8081/admin/config -H 'Content-Type: application/json' -d '{"delayMs":12000,"recordPaymentOnTimeout":true}'
```

v1 lives in `Controllers/ElectroCoController.cs` (+ DTOs). ElectroCo v2 should be added beside it as a new controller under `/api/v2`.
