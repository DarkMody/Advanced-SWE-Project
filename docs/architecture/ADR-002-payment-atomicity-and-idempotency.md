# ADR-002: Claim requests and reserve funds atomically

- **Status:** Accepted
- **Decision owners:** Member 1 and Member 2 (shared hard cases #1 and #4).

## Context

Clients retry when a response is slow, and two distinct payments can race for one wallet balance. An in-memory idempotency check or a balance read followed by a later write can create duplicate charges or a negative balance.

## Decision

The database workflow must claim `(customer_id, idempotency_key)` under a unique constraint and compare the saved request hash. A matching duplicate returns the saved result; a different payload with the same key is a conflict. For a new request, the same transaction records the attempt, reads current fraud and daily-limit inputs, evaluates the payment checks, locks the wallet row (or uses a version-checked update), verifies available funds, writes the hold ledger entries, creates the payment, stores the idempotency result, and appends status/audit history. A rejection is also saved for that key and audited without a hold.

The transaction commits before any biller network request. A biller timeout moves the payment to `Unknown` and retains the hold until a later confirmed refusal or reconciliation result releases it.

## Consequences

- Hard case #1: concurrent requests with one key create at most one payment and one hold.
- Hard case #4: simultaneous debits cannot spend more than the wallet's available balance.
- PostgreSQL uniqueness plus row locking/optimistic versioning, rather than process memory, coordinates multiple API instances.
- External biller latency never holds a database transaction open.
- Member 2 owns SQL and transaction implementation; the payment core supplies the orchestration and fraud policy.
