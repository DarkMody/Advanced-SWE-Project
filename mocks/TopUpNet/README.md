# TopUpNet mock server

Mock of the TopUpNet mobile top-up biller for PayLink. **REST/JSON, asynchronous**: it replies `ACCEPTED` first, then calls PayLink's **callback URL** with `SUCCESS` or `FAILED`. In-memory, no database. Port from `PORT` (8080 in Docker).

```bash
cd TopUpNet.Mock && PORT=8083 dotnet run          # local
docker build -t topupnet-mock . && docker run --rm -p 8083:8080 topupnet-mock
dotnet test TopUpNet.Mock.Tests
```

## Endpoints

| Endpoint | Purpose |
|---|---|
| `POST /api/v1/topups` | Request a top-up (answers 202 `ACCEPTED`; the result comes by callback) |
| `GET /api/v1/topups/{reference}` | Status query: `ACCEPTED`, then `SUCCESS` or `FAILED` (used by the Unknown re-query) |
| `GET /api/v1/settlement?date=yyyy-MM-dd` | Settlement CSV of completed **successful** top-ups (UTC day): `reference,topUpNetReference,phoneNumber,amount,completedAt` |
| `GET /health` | Health check (not affected by mode) |
| `GET`, `POST /admin/config` | Read / change behaviour |
| `POST /admin/reset` | Delete recorded top-ups (callbacks already scheduled still fire) |

### Accept

```json
POST /api/v1/topups
{ "reference": "PL-1", "phoneNumber": "01012345678", "amount": 50.00, "callbackUrl": "http://api:8080/api/callbacks/topupnet" }
```

| Case | Result |
|---|---|
| OK | 202 `{ "status": "ACCEPTED", "reference": "PL-1", "topUpNetReference": "TN-..." }` |
| Amount <= 0 or more than 2 decimals | 200 `{ "status": "REJECTED", "errorCode": "INVALID_AMOUNT" }` |
| Same `reference` again, same content | 202, same `topUpNetReference`, **no second callback** |
| Same `reference`, different phone/amount | 409 `REFERENCE_CONFLICT` |
| Bad phone (must be 01[0125] + 8 digits) / bad callback URL / missing fields | 400 `INVALID_PHONE_NUMBER` / `INVALID_CALLBACK_URL` / `INVALID_REQUEST` |

### Callback (TopUpNet -> PayLink)

`POST <callbackUrl>` with a JSON body; PayLink should answer 2xx:

```json
{ "reference": "PL-1", "topUpNetReference": "TN-...", "status": "SUCCESS", "reason": null, "completedAt": "2026-12-14T10:00:00+00:00" }
```

`status` is `SUCCESS` or `FAILED`; `reason` is set when `FAILED`. If PayLink's endpoint is down the mock logs a warning and does not retry.

## Behaviour settings

Env vars at start-up, or `POST /admin/config` (only the fields you send change):

| Setting | Env var | Default | Meaning |
|---|---|---|---|
| `mode` | `TOPUPNET_MODE` | `Normal` | `Normal`; `Fail` (accept answers `REJECTED`, status query 422); `Down` (503) |
| `acceptDelayMs` | `TOPUPNET_ACCEPT_DELAY_MS` | `100` | Delay before answering "accepted" |
| `callbackDelayMs` | `TOPUPNET_CALLBACK_DELAY_MS` | `3000` | Time until the final result (the real biller takes minutes) |
| `callbackOutcome` | `TOPUPNET_CALLBACK_OUTCOME` | `Success` | `Success` or `Failed` |
| `failureReason` | `TOPUPNET_FAILURE_REASON` | `OPERATOR_REJECTED` | `reason` sent when `Failed` |
| `callbackEnabled` | `TOPUPNET_CALLBACK_ENABLED` | `true` | `false`: never calls back, so the payment stays Unknown; the status query and the settlement file still resolve it |
| `duplicateCallback` | `TOPUPNET_DUPLICATE_CALLBACK` | `false` | `true`: the same callback is sent twice (hard case #6) |
| `errorCode` | `TOPUPNET_ERROR_CODE` | `OPERATOR_UNAVAILABLE` | Code returned in Fail mode |

The outcome and completion time are fixed when a top-up is accepted (from the settings at that moment).

## Hard case #6 (callback twice)

```bash
curl -X POST localhost:8083/admin/config -H 'Content-Type: application/json' -d '{"duplicateCallback":true,"callbackDelayMs":500}'
# accept a top-up -> after 0.5 s PayLink receives the same SUCCESS callback twice
```

## Notes

- The mock calls whatever `callbackUrl` you send. In Docker Compose use the service name, not `localhost`.
- The settlement file uses UTC days and lists only successful top-ups that are already final.
