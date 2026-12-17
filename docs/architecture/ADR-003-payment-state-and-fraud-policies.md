# ADR-003: Explicit payment states and composable fraud checks

- **Status:** Accepted
- **Decision owner:** Member 1

## Context

Payment states control whether funds are held, captured, or released. Scattered status assignments allow impossible transitions. Fraud and limit rules also need an explicit order and configuration rather than hard-coded business values.

## Decision

Use the `PaymentState` enum and `PaymentStatePolicy` as the single in-process transition vocabulary. Every successful transition has a reason and timestamp and is appended to `payment_status_history` in the same transaction as the related ledger/audit change. Final states (`Completed`, `Rejected`, and `Refunded`) cannot transition again. `Unknown` retains the hold and may resolve only to `Completed` or `Failed`.

Compose account/amount, daily-limit, and velocity checks as a Chain of Responsibility. The workflow supplies a current, transaction-consistent context and configured thresholds. A daily total counts principal only and uses Cairo's calendar day; attempts use a sliding window and duplicate idempotency requests are excluded.

## Consequences

- Callbacks and synchronous biller replies use the same transition policy.
- Each rule can be reviewed independently and receives values from configuration/database snapshots.
- The database workflow remains responsible for locking counters and committing the decision with the hold; the chain itself is pure business logic.
- A failed payment's hold release and `Refunded` transition must be one atomic operation.
