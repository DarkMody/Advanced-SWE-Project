# Biller Integration

One module that owns everything about talking to billers: adapters (one per biller), the gateway, callbacks, the Unknown re-query and the nightly reconciliation. Other modules never see HTTP, XML, JSON field names or a biller's error codes (US-25).

```
Payment Processing ──> IBillerGateway ──> BillerAdapterFactory ──> IBillerAdapter (ElectroCo | AquaCo | TopUpNet)
        ^                                                              │ HTTP / SOAP
        │ IPaymentOutcomeHandler (port)                                 v
        ├── Callbacks (TopUpNet calls us)        biller
        ├── Requery (Command, 1 / 5 / 15 min)
        └── Reconciliation (nightly, settlement files)
```

## 1. Gateway: what Payment Processing calls

```csharp
Task<BillInquiryResult>   InquireAsync(BillInquiryRequest request, CancellationToken ct = default);
Task<BillerPaymentResult> PayAsync(BillerPaymentRequest request, CancellationToken ct = default);
Task<BillerPaymentResult> QueryStatusAsync(string billerCode, string reference, CancellationToken ct = default);
```

The gateway never throws because a biller failed. It throws only for setup errors (`UnknownBillerException`, `BillerConfigurationException`) and when the caller cancels.

- `Fields` are keyed by `biller_input_fields.field_name` (`meter_number`, `subscriber_number`, `phone_number`: see `BillerFieldNames`), the same data as `payments.input_data`.
- `Reference` is `payments.reference`, sent to the biller so a retry is recognised.
- `Amount` is always EGP (pounds). Converting is the adapter's job.

### Outcome -> payment state (section 2.5)

| `BillerOutcome` | Meaning | Payment Processing does |
|---|---|---|
| `Confirmed` | Biller paid it | SentToBiller -> **Completed** (hold becomes charge, fee, commission) |
| `Refused` | Biller refused / rejected the request | SentToBiller -> **Failed**, release the hold, notify with a clear reason (`ErrorCode`, `Message`) |
| `Pending` | Accepted, the answer comes later by callback (TopUpNet) | Stay in **SentToBiller**; schedule a re-query (see section 4) |
| `Unknown` | No answer in time (10 s), or an answer we cannot trust | SentToBiller -> **Unknown**, the hold stays, tell the customer it is being processed. Store `payments.next_query_at = RetryPolicy.FirstQueryAt(now)` |
| `NotReached` | The request never reached the biller (connection refused, DNS, 503) | The biller cannot have processed it: -> **Failed**, release the hold. *(Decision to confirm.)* |
| `NotFound` | Status query only: the biller has no record | Re-query logic decides (section 4) |

Inquiry: `InquiryStatus` is `Found` (amount due, customer name, bill reference), `NotFound`, `Rejected` or `Unavailable`. TopUpNet has no inquiry (`Rejected` / `INQUIRY_NOT_SUPPORTED`): a top-up has no bill.

## 2. Ports: what the other modules implement

The module defines these interfaces; Payment Processing (M1) and the data layer (M2) implement them. Nothing here depends on a database.

| Port | Implemented by | Used for |
|---|---|---|
| `IPaymentOutcomeHandler.ApplyAsync(reference, result, source, ct)` | Payment Processing | Applies a late answer (callback, re-query, reconciliation) to the payment state machine |
| `IUnknownPaymentStore` | Data layer (payments table) | `GetDueAsync` and `ScheduleNextAsync`: reads/writes `query_attempts` and `next_query_at` |
| `IBillerCallbackLog.RecordAsync` | Data layer (`biller_callbacks`) | Stores every callback |
| `IReconciliationPaymentReader.GetForDayAsync` | Data layer (payments) | The payments of one biller on one UTC day |
| `IReconciliationStore` | Data layer (`settlement_files`, `reconciliation_items`) | Saves and reads the report, marks items reviewed |

**Contract of `IPaymentOutcomeHandler`** (the one that matters for money):
- Only `Confirmed` (-> Completed) and `Refused` (-> Failed, release the hold) are passed.
- It must be **atomic and idempotent**: two concurrent calls for the same payment apply the outcome once; the second returns `AlreadyFinal` and creates no ledger entries. Valid in states SentToBiller and Unknown only.
- Returns `UnknownReference` when no payment has the reference.

## 3. Callbacks (TopUpNet, FR-14)

`POST /api/callbacks/topupnet` with `{ reference, topUpNetReference, status: SUCCESS | FAILED, reason, completedAt }`.

| Case | Result |
|---|---|
| First callback | Payment Completed (SUCCESS) or Failed (FAILED); logged with `is_duplicate = false`. HTTP 200 |
| Payment already final (duplicate, hard case #6, US-24) | Nothing changes, no ledger entries; logged with `is_duplicate = true`. HTTP 200, so the biller stops retrying |
| Unknown payment reference (US-23) | HTTP 404, logged as a warning (`biller_callbacks.payment_id` is required, so it cannot be stored) |
| Bad status or missing fields | HTTP 400 |

The callback URL TopUpNet is given is `Billers:TOPUPNET:Extra:CallbackUrl`.

## 4. Re-query of Unknown payments (Command pattern)

`RetryPolicy`: ask again after 1, 5 and 15 minutes (`Requery:DelaysMinutes`), each measured from the previous attempt; after the third, stop and wait for reconciliation.

- `IRequeryCommand` / `RequeryPaymentCommand`: one re-query of one payment, as an object.
- `RequeryRunner` (invoker): finds the due payments, creates a command for each, runs them; one failure does not stop the others.
- `RequeryBackgroundService`: polls every `Requery:PollSeconds` (30).
- `Confirmed` / `Refused` -> applied through `IPaymentOutcomeHandler`, no more queries. `Pending`, `Unknown`, `NotReached`, `NotFound` -> next attempt, or (after the last) `next_query_at = null`.
- **Payment Processing sets `next_query_at`** when a payment becomes Unknown (`RetryPolicy.FirstQueryAt`), and also for a Pending payment that waits for a callback.

## 5. Reconciliation (FR-26)

Nightly at `Reconciliation:RunAtUtc` (00:30 UTC) for yesterday (UTC), or on demand: `POST /api/admin/reconciliation/run?date=yyyy-MM-dd`.

For each biller: fetch its settlement file (one `ISettlementSource` per biller, in the adapter folder), compare with PayLink's payments of the day.

| Situation | Result | Action |
|---|---|---|
| In file, payment Completed, same amount | `MATCHED` | none |
| In file, different amount | `AMOUNT_MISMATCH` | flagged, never auto-resolved |
| In file, payment **Unknown**, same amount | `STATUS_MISMATCH`, resolution `AUTO_COMPLETED` | payment Completed |
| In file, payment Failed / Rejected / Refunded / SentToBiller (hard case #7) | `STATUS_MISMATCH` | flagged for support |
| In file, no PayLink payment | `MISSING_IN_PAYLINK` | flagged |
| Not in file, payment **Unknown** | `MISSING_IN_SETTLEMENT`, resolution `AUTO_FAILED` | payment Failed (hold released) |
| Not in file, payment Completed or SentToBiller | `MISSING_IN_SETTLEMENT` | flagged |
| Not in file, payment Failed / Rejected / Refunded | nothing (correctly absent) | none |

A biller whose file is missing or unreadable is reported (`NO_FILE`, `SETTLEMENT_FETCH_FAILED`) and **no payment is changed** for it.

Endpoints: `GET /api/admin/reconciliation?date=` (the report: summary, per-biller status, items), `POST .../run`, `POST .../items/{id}/review` with `{ "reviewer": "..." }`. `needsReview` = a difference that nothing and nobody has dealt with yet. Add authorization (admin / support) when Accounts exists.

## 6. Wiring (once, in `Program.cs`)

```csharp
builder.Services.AddControllers();                                   // callback + reconciliation controllers
builder.Services.AddBillerIntegration(builder.Configuration);        // adapters, gateway, callbacks, re-query, reconciliation
// the ports of section 2, implemented by Payment Processing and the data layer:
// builder.Services.AddScoped<IPaymentOutcomeHandler, ...>();  IUnknownPaymentStore, IBillerCallbackLog, IReconciliationPaymentReader, IReconciliationStore
builder.Services.AddBillerBackgroundJobs(builder.Configuration);     // re-query poller + nightly job (after the ports exist)
...
app.MapControllers();
```

`AddBillerIntegration` registers **placeholders** for the five ports (`PortNotImplementedException`: "... is not implemented yet"), so the application starts, also in the Development environment, before the other modules exist. A real implementation registered with `AddScoped<IPaymentOutcomeHandler, ...>()` (before or after `AddBillerIntegration`) replaces the placeholder. Until then `POST /api/callbacks/topupnet` and the reconciliation endpoints answer HTTP 500. Add `AddBillerBackgroundJobs` only after all five ports are implemented.

Docker Compose environment variables use `__`, e.g. `Billers__ELECTROCO__BaseUrl: http://electroco:8080`, `Billers__TOPUPNET__Extra__CallbackUrl: http://api:8080/api/callbacks/topupnet`.

## 7. Adding a biller (US-28, hard case #8)

1. A folder `Adapters/<Name>/` with the adapter (`IBillerAdapter`), its wire types, and a settlement source (`ISettlementSource`); a callback controller if the biller calls back.
2. A `Billers:<CODE>` configuration section.

Adapters and settlement sources are discovered automatically. Nothing outside `BillerIntegration/` and configuration changes.

## 8. Hard cases covered here

| # | Test |
|---|---|
| 2 | `BillerGatewayTests.Pay_BillerTooSlow_IsUnknown_NotAnException`, `RequeryTests.TheSchedule_IsOneFiveThenFifteenMinutes_ThenItWaitsForReconciliation` |
| 3 | `AquaCoAdapterTests.Pay_AnyOtherResultCode_IsRefused_WithAquaCosReason` |
| 6 | `BillerCallbackServiceTests`, `TopUpNetCallbackControllerTests` |
| 7 | `ReconciliationServiceTests.PaymentFailedHereButSettledByTheBiller_IsFlagged_NotChanged` |
| 8 | `BillerGatewayTests.NewBiller_NeedsOnlyAnAdapterAndConfiguration_HardCase8` |
