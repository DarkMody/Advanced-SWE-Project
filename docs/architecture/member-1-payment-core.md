# Member 1: Payment core and architecture

This note maps the Member 1 implementation to the shared requirements. Comments in the C# files explain each rule and its integration boundary.

## Payment path

1. Normalize and validate the command, including its customer, biller, idempotency key, and decimal amounts.
2. Call `IPaymentWorkflowStore.TryBeginAsync`. Its database transaction claims the key, evaluates fraud checks against current data, verifies funds, writes the hold and payment history, and commits. Rejections and duplicates return without calling a biller.
3. Resolve the configured biller adapter and send the normalized `BillerPayment`. Protocol details remain inside the adapter.
4. Map a confirmed response to `Completed`, a refusal to `Failed` plus hold release, an accepted asynchronous response to `SentToBiller`, and a timeout/unavailable response to `Unknown` while keeping funds held.
5. Callback and re-query results use the same store transitions. The store must make state, ledger, commission, and audit updates idempotent and atomic.

The store is an intentional interface: Member 2 owns database migrations and wallet/idempotency transactions, while Member 3 owns biller adapters and callback validation. The API skeleton currently has no persistence implementation or payment endpoint, so those contracts are ready for the module owners to wire in.

## State transition contract

| From | Allowed next state | Money rule |
|---|---|---|
| Initiated | FundsHeld, Rejected | Rejection has no hold |
| FundsHeld | SentToBiller, Failed | Commit hold before external call |
| SentToBiller | Completed, Failed, Unknown | Completion captures once; timeout retains hold |
| Unknown | Completed, Failed | Never release until a confirmed failure |
| Failed | Refunded | Release hold once, atomically |
| Completed, Rejected, Refunded | None | Final states |

These names align with `payments.status`, `payment_status_history`, and the existing payment state diagram. Transitions must be persisted with their reason and timestamp.

## Fraud and limits

`PayLinkFraudChecks.CreateDefaultChain()` evaluates blocked accounts and single-payment limits, then daily principal limits, then velocity. The context contains configuration values and current counters rather than embedding policy numbers in code. The database transaction must supply a consistent context while locking the customer/agent counters and wallet. Cairo local midnight defines a daily window; daily totals include `Completed`, `FundsHeld`, `SentToBiller`, and `Unknown`, and exclude the fee. Agent submissions count against the customer's daily limit; the agent's velocity applies only to repeated submissions on the same customer.

## Hard cases #1 and #4

- **#1 duplicate request:** Member 2 must enforce a unique `(customer_id, idempotency_key)`. The winning request stores the payload hash and result; same-hash retries replay it; a different hash is a conflict. The key claim and hold creation share a transaction.
- **#4 concurrent spending:** Member 2 must lock the wallet row or use a checked version update while summing/using the ledger-derived available balance. The hold is conditional on sufficient funds and commits with the payment. A read followed by an unlocked debit is not safe.

## Architecture and quality analysis

### Availability

The modular monolith avoids network hops between wallet, payment, and audit writes, so local database transactions protect money invariants. Biller calls are outside those transactions and each biller has its own adapter and timeout, so one slow provider does not hold wallet locks or block a different provider's code path. `Unknown` gives the system a durable recovery state when the remote outcome cannot be known immediately.

### Performance

The target is 100 payments/second for 60 seconds (6,000 requests). The hot path should use async I/O, bounded biller connection pools, indexed lookups for idempotency and payment references, and short wallet transactions. Velocity counts need an indexed `(account_id, attempted_at)` access path; daily totals need a status/date index or a transactionally maintained counter. Do not hold database connections while waiting on billers. Measure 6,000 requests against mocks and report throughput, p95 latency, errors, database pool wait, and biller-specific results. The current repository has no load-test harness, so no throughput number is claimed yet.

### Modifiability

The payment core sees a normalized adapter contract and a workflow-store contract. Adding a protocol or biller should touch its adapter and configuration only. State names match the shared diagrams; persistence fields and transactional ownership match the supplied ERD. This separation lets Members 2 and 3 implement their parts without moving billing protocol or SQL concerns into payment orchestration.
