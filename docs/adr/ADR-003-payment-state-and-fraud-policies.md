# ADR-003: Transition-table state machine and ordered fraud checks

- **Status:** Accepted
- **Date:** 2026-12-16
- **Decision owner:** Member 1; persistence implementation coordinated with Member 2.

## Context

Payment actions depend on the current status: a hold is captured only on a confirmed result, released on a confirmed failure, and kept while the result is uncertain. Fraud checks have an intentional order: blocked-account and single-payment checks, then daily principal limit, then velocity. The state vocabulary is small and persisted as strings in the database and design diagrams.

## Decision

Represent payment lifecycle as `PaymentState` plus the central `PaymentStatePolicy` transition table. Both in-memory and PostgreSQL stores validate transitions before applying them. `MoveAsync` locks the payment row and commits state history, ledger, commission, and audit work together. A failure releases the existing hold; the persisted state becomes `Refunded`, with `Failed → Refunded` recorded in transition history.

Represent fraud checks as a Chain of Responsibility: each independent check either rejects with a decision or passes to the next. `CreateDefaultChain` builds the fixed order: `AccountAndAmountCheck`, `DailyLimitCheck`, then `VelocityCheck`. The store supplies transaction-consistent values, including attempt counts already filtered by configured `VelocityWindow`.

## State representation alternatives

| Alternative | Benefits | Costs and reason not selected |
|---|---|---|
| **Enum plus transition table (selected)** | Small fixed lifecycle, status maps directly to the persisted column, and all legal edges are reviewable in one place | State-specific behavior remains in the coordinator/store, so those components must continue to use the policy. |
| GoF State Pattern with one class per state | Useful when each state has substantial behavior or different collaborators | Adds classes and state-object persistence/mapping for eight simple statuses. It is unnecessary for the current lifecycle. |
| Direct enum assignments in services | Minimal code initially | Distributes transition rules and allows illegal jumps; this is the failure mode the central table avoids. |

The current code is therefore a **state machine implemented with an enum and transition table**. It is not the GoF State Pattern: no state objects delegate behavior. “State Pattern” in earlier ownership notes should be read as “payment state machine.”

## Fraud-chain alternatives

| Alternative | Benefits | Costs and reason not selected |
|---|---|---|
| **Chain of Responsibility (selected)** | Keeps each check small, explicit, ordered, and short-circuiting; configuration/current counters arrive as one context | Mutable links from `SetNext` can form a cycle if misused. The production builder creates a fixed acyclic chain; callers should not relink a shared chain. |
| One combined validator method | Less object setup and straightforward for one or two checks | Becomes a long condition block as checks grow and makes ordering/reuse harder to review. |
| A rules collection with all checks evaluated | Easy to add rules from a collection | May run checks after a decisive rejection and needs an explicit aggregation/order policy; it does not improve this small fixed sequence. |

## Data ownership

Payment Processing owns lifecycle vocabulary and orchestration. Accounts & Wallet owns the effects of holds, capture, and release. The persistence store owns locking, evaluating the chain against current database data, enforcing auto-block expiry, and atomically writing each transition and related money records. Biller Integration maps callbacks, re-query responses, and settlement outcomes to the same payment outcome port; it does not set state directly.

## Known limitations to keep visible

- `FraudCheck.SetNext` does not reject a self-link or longer cycle. `CreateDefaultChain` itself is safe, but this public mutator can create unbounded recursion if future code misuses it.
- `FraudCheckContext` is a public record and the checks assume sensible configuration/counter values. The store currently supplies those values from persisted settings and filters attempts by the configured time window.
- A successful `Failed → Refunded` transition represents release of a hold, not return of previously captured funds. This is the agreed persisted vocabulary and must not be mistaken for a separate captured-funds refund.
- Database status is stored as text; reading an unrecognized value with `Enum.Parse` fails loudly. The application validates normal writes, but the database schema does not independently enumerate every allowed status.
