# AquaCo mock server

Mock of the AquaCo water biller for PayLink. **SOAP-style XML over HTTP**, slow (2 to 4 s by default), its own field names and numeric result codes, and it **rejects payments above the bill amount**. In-memory, no database. Port from `PORT` (8080 in Docker).

```bash
cd AquaCo.Mock && PORT=8082 dotnet run          # local
docker build -t aquaco-mock . && docker run --rm -p 8082:8080 aquaco-mock
dotnet test AquaCo.Mock.Tests
```

## Endpoints

| Endpoint | Purpose |
|---|---|
| `POST /soap/water` | The SOAP endpoint (`Content-Type: text/xml`). The operation is the first element in `soap:Body` |
| `GET /api/settlement?date=yyyy-MM-dd` | Settlement CSV (UTC day, default today): `transactionId,receiptNo,subscriberNo,amount,paidAt` |
| `GET /health` | Health check (not affected by mode) |
| `GET`, `POST /admin/config` | Read / change behaviour (JSON) |
| `POST /admin/reset` | Delete recorded payments |

Seed subscribers (7 digits): `7001001` Hoda Fathy 180.75 · `7001002` Karim Adel 95.00 · `7001003` Nadia Ezzat 420.00 · `7001004` Tarek Nabil 0.00.

## Operations

Request and response (namespace `http://aquaco.example/water`, ignored when reading):

| Request | Fields | Response fields |
|---|---|---|
| `InquireBillRequest` | `SubscriberNo` | `ResultCode`, `ResultMessage`, `SubscriberNo`, `SubscriberName`, `BillAmount`, `BillNo` |
| `SubmitPaymentRequest` | `TransactionId`, `SubscriberNo`, `PaidAmount` | `ResultCode`, `ResultMessage`, `TransactionId`, `ReceiptNo`, `PaymentDate` |
| `GetPaymentStatusRequest` | `TransactionId` | `ResultCode`, `ResultMessage`, `TransactionId`, `ReceiptNo`, `PaymentState` (`PAID`), `PaymentDate` |

Example:

```bash
curl -X POST localhost:8082/soap/water -H 'Content-Type: text/xml' -d '
<soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/"><soap:Body>
  <SubmitPaymentRequest xmlns="http://aquaco.example/water">
    <TransactionId>PL-1</TransactionId><SubscriberNo>7001001</SubscriberNo><PaidAmount>180.75</PaidAmount>
  </SubmitPaymentRequest>
</soap:Body></soap:Envelope>'
```

Business results are HTTP 200 with a `ResultCode` (AquaCo style). `TransactionId` is idempotent: same id and same content returns the first receipt.

| ResultCode | Meaning |
|---|---|
| `0` | OK |
| `1001` | Subscriber not found |
| `1002` | Invalid request (missing or malformed field) |
| `1003` | Invalid amount (<= 0, not a number, more than 2 decimals) |
| `1004` | Transaction not found (status query) |
| `2001` | **Amount above the bill amount** (payment rejected, not recorded) |
| `2002` | Same `TransactionId` used with different data |
| `3001` | Service error (default code in Fail mode; configurable) |

Protocol errors are SOAP Faults: malformed XML or unknown operation gives HTTP 400 (`soap:Client`); wrong content type gives 415; Down mode gives 503 (`soap:Server`).

## Behaviour settings

Env vars at start-up, or `POST /admin/config` (only the fields you send change):

| Setting | Env var | Default | Meaning |
|---|---|---|---|
| `mode` | `AQUACO_MODE` | `Normal` | `Normal`; `Fail` (every operation answers `ResultCode` = `errorCode`); `Down` (503) |
| `minDelayMs`, `maxDelayMs` | `AQUACO_MIN_DELAY_MS`, `AQUACO_MAX_DELAY_MS` | `2000`, `4000` | Random delay in this range (set both equal for a fixed delay, both 0 for tests) |
| `errorCode` | `AQUACO_ERROR_CODE` | `3001` | `ResultCode` returned in Fail mode |
| `recordPaymentOnTimeout` | `AQUACO_RECORD_ON_TIMEOUT` | `true` | `true`: payment is recorded first, then the answer is slow (a later status query finds it). `false`: if the caller gives up during the delay, nothing is recorded |

## Hard case #3 (AquaCo refuses with an error code)

```bash
curl -X POST localhost:8082/admin/config -H 'Content-Type: application/json' -d '{"mode":"Fail","errorCode":"3055","minDelayMs":0,"maxDelayMs":0}'
# or, without changing mode: pay more than the bill -> ResultCode 2001
```

## Notes

- Seed bills are static: paying does not reduce `BillAmount`.
- The settlement file uses UTC days.
