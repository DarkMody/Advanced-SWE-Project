# Member 1: Payment core and architecture report

This report describes the current implementation and module boundaries. The design is a modular monolith: payment processing coordinates workflow, the persistence store owns transactions, and Biller Integration owns provider protocols and outcome sources.

## Payment path

1. The endpoint validates the request, canonicalizes the fields, calculates a request hash, and requires an idempotency key.
2. `PostgresPayLinkStore.TryBeginAsync` locks the customer account/wallet, checks the idempotency record and request hash, reads fraud inputs, evaluates the chain, writes the payment and attempt, and commits the hold with its ledger and audit record in one transaction. Same-key/same-hash requests replay the existing payment; changed payloads conflict. The in-memory store mirrors the contract for tests.
3. `PaymentProcessingService` records `SentToBiller` and schedules re-query before making the external call. `IBillerGateway` and its adapters normalize ElectroCo REST, AquaCo SOAP, and TopUpNet asynchronous responses.
4. A confirmed response captures the hold; a refusal releases the hold. Pending and uncertain outcomes keep funds held. Unknown payments can be resolved by re-query or reconciliation.
5. `PaymentOutcomeHandler` sends callback, re-query, and reconciliation results through store `MoveAsync`. The store locks and validates the payment state, then commits status, ledger, commission, transition history, and audit updates together.

## State transition contract

| From | Allowed next state | Money rule |
|---|---|---|
| Initiated | FundsHeld, Rejected | Rejection has no hold |
| FundsHeld | SentToBiller, Failed | Commit hold before external call |
| SentToBiller | Completed, Failed, Unknown | Completion captures once; timeout retains hold |
| Unknown | Completed, Failed | Retain funds until a final result |
| Failed | Refunded | Release hold once, atomically |
| Completed, Rejected, Refunded | None | Final states |

These names align with the `Payments.State` column, `PaymentStateTransitions`, and the existing diagram. In the current store, `Failed` is recorded as an intermediate history edge and the payment row is persisted as `Refunded` in the same transaction. Here, `Refunded` means the still-held money was released; it does not mean previously captured money was returned.

## Fraud and limits

`PayLinkFraudChecks.CreateDefaultChain()` evaluates account/amount, daily principal limit, and velocity. Both stores build the context from persisted settings and current counters. They count attempts inside the configured `VelocityWindow`, exclude a duplicate key before recording a new attempt, and persist velocity blocks with expiry. PostgreSQL serializes submissions for a customer by locking that account/wallet row before reading counters and balance. The daily window starts at Cairo midnight; payment principal is counted except for Rejected, Failed, and Refunded states, and the fee is excluded. Agent payments count against the customer's daily limit; agent velocity counts repeated attempts on that same customer.

## Shared hard cases

- **#1 duplicate request:** A database unique constraint and a customer-wallet lock serialize a customer's requests. Same request hashes return the previous payment; a different hash raises `IdempotencyConflictException`; duplicates do not insert another attempt.
- **#4 concurrent spending:** The store locks the wallet, checks the ledger-derived available balance, and writes the hold inside the payment transaction. `WalletConcurrencyHardCase4Tests` checks the one-success/remaining-balance invariant against the in-memory implementation. PostgreSQL concurrency still requires a running PostgreSQL instance for integration verification.

## Modifiability analysis

Payment processing depends on workflow and outcome ports instead of provider protocols. Each adapter translates a provider's wire format into shared outcomes, and the registry/factory routes the call. Callback, re-query, and settlement results share `PaymentOutcomeHandler`, so they do not each implement a separate state mutation path. A provider protocol change should remain in its adapter and configuration; schema changes remain with the persistence owner.

The fraud rules are small linked handlers, which makes rule order explicit and each check reviewable. The mutable `SetNext` method can form a cycle if misused; the default builder creates a fixed acyclic chain. The payment lifecycle is an enum plus transition-table state machine, not the GoF State Pattern. See [the pattern review](../patterns/chain-of-responsibility-and-state.md) and [ADR-003](../adr/ADR-003-payment-state-and-fraud-policies.md).

## Availability analysis

The API can use PostgreSQL or the seeded in-memory store. PostgreSQL transactions protect money/state changes, while biller calls happen outside those transactions. A timeout becomes `Unknown` and keeps the hold; the registered re-query poller retries uncertain outcomes, and the nightly reconciliation service can resolve unknown payments from settlement files. Mock billers provide independent response/failure settings for checking that one provider issue does not block another provider's call path.

There are recovery windows in the current ordering: the hold commits as `FundsHeld`, then `SentToBiller` commits, then re-query scheduling is written, then the biller is called. A crash after the hold or state commit but before the schedule write can leave a payment without a due query; a crash after schedule insertion can be recovered by the poller. The project has no outbox in the current architecture, so this needs a focused persistence/recovery review before production use. Callback safety also relies on each biller adapter's authentication and payload validation before calling the shared outcome handler.

## Performance analysis

The target is 100 payments/second for 60 seconds (6,000 submissions). Existing indexes support customer payment history, customer/time attempt lookups, idempotency uniqueness, and due re-query selection. The PostgreSQL hot path performs several sequential configuration and counter queries inside a short transaction, then ledger and audit writes. A customer row lock intentionally serializes that customer's submissions; separate customers can proceed concurrently. Biller I/O is asynchronous and outside database transactions.

Functional suites passed or were reported separately in [the load-testing page](../load-testing.md). No constant-arrival-rate test or measured 100/s throughput result is available yet; the current results are correctness checks, not a capacity claim.
