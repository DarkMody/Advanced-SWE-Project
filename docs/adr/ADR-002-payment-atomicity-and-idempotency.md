# ADR-002: Transactional idempotency and wallet reservation

- **Status:** Accepted
- **Date:** 2026-12-16
- **Decision owners:** Member 1 (payment contract) and Member 2 (store and schema).

## Context

Payment requests can be retried, and distinct requests can race for the same wallet balance. A duplicate charge or a negative available balance is unacceptable. A payment also calls an external biller, whose response cannot participate in a PostgreSQL transaction.

## Decision

For a new request, `TryBeginAsync` claims `(CustomerAccountId, IdempotencyKey)`, checks its request hash, records the attempt, reads the current limit/velocity inputs, checks the ledger-derived balance, inserts the payment and history, and writes the hold and audit entry in one transaction. PostgreSQL locks the customer account/wallet row and the schema has a unique idempotency constraint. Same-key/same-hash requests replay the existing payment; same-key/different-hash requests throw `IdempotencyConflictException`.

The store commits the hold before `PaymentProcessingService` calls the biller. `MoveAsync` locks the payment row and applies state, ledger, commission, history, and audit changes atomically. Unknown outcomes retain the hold and are scheduled for re-query; no database transaction is held during the network call.

## Alternatives considered

| Alternative | Benefits | Costs and reason not selected |
|---|---|---|
| In-process key cache and wallet lock | Fast and simple for one process | Loses keys on restart and cannot coordinate multiple API instances. Not safe for production idempotency or balances. |
| **PostgreSQL transaction, unique key, and row locks (selected)** | Durable duplicate handling and a single atomic boundary for balance, payment, ledger, and audit changes | Serializes writes for the same wallet; appropriate because each transaction is short and biller I/O happens after commit. |
| Optimistic versions/serializable transactions with retry | Can reduce waits under low contention and detect conflicting updates | Adds retry/conflict handling and still needs durable uniqueness. The current store uses explicit row locks, which are direct to reason about for the wallet hard case. |

## Data ownership

The payment module owns the meaning of a payment request, request hash, and state transition. The Accounts & Wallet module owns balance rules and ledger semantics. `PostgresPayLinkStore` owns transaction ordering and persistence across `Payments`, `IdempotencyRecords`, `PaymentSubmissionAttempts`, `PaymentStateTransitions`, `LedgerEntries`, and `AuditRecords`; the in-memory implementation mirrors that contract for tests. Biller adapters own remote calls and do not claim keys or move wallet money.

## Consequences

- Hard case #1 is enforced by the unique constraint plus a customer-wallet lock before duplicate lookup; duplicates do not insert a new attempt.
- Hard case #4 is enforced by the wallet lock and ledger balance check before writing the hold.
- A biller timeout is recorded as `Unknown` with funds held, and durable query scheduling allows later resolution.
- If the database transaction fails, the request does not reach the biller because `TryBeginAsync` has not returned a committed payment.
- A process failure after the hold commits but before the re-query schedule is stored can leave a `FundsHeld` or `SentToBiller` payment without an automatic query. A failure after the schedule is committed can be recovered by the poller. The schedule and state are not currently one atomic write, so this gap remains visible for a later recovery review.
