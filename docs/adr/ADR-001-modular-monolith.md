# ADR-001: Modular monolith with explicit module boundaries

- **Status:** Accepted
- **Date:** 2026-12-16
- **Decision owners:** Member 1 (architecture); each module owner owns its rules and public ports.

## Context

PayLink has one ASP.NET API, one PostgreSQL database, and a small team implementing payment, wallet, biller, and operations modules in parallel. The modules need to share atomic payment and wallet operations while keeping biller protocol details and administration rules out of the payment core. The project target is 100 payments/second for one minute; no measured result currently requires separate deployments.

## Decision

Keep one deployable ASP.NET application organized around business modules. Modules call one another through their existing ports and share the `IPayLinkStore` persistence boundary. The persistence implementation owns database transactions and writes to all participating tables atomically. Biller-specific HTTP/XML/callback behavior stays in `BillerIntegration`; `PaymentProcessingService` coordinates normalized payment outcomes.

### Alternatives considered

| Alternative | Benefits | Costs and reason not selected |
|---|---|---|
| Microservice per business module | Independent deployment and scaling; stronger process isolation | Adds network failures, deployment/configuration overhead, and distributed money consistency. The current team and measured load do not justify it. |
| Layered monolith with shared services and no module ports | Fewer interfaces and less initial wiring | Payment logic would depend directly on wallet, catalog, and protocol implementations, making parallel work and later changes more coupled. |
| **Modular monolith (selected)** | One deployment and one local transaction boundary, with module contracts that support parallel implementation | Requires discipline to keep module-owned data access behind the agreed store and ports. This is the best fit for the current scale and team. |

## Data ownership

| Data | Business owner | Persistence owner / boundary |
|---|---|---|
| Accounts, account status/blocks, wallet and ledger | Accounts & Wallet module (Member 2) | `IPayLinkStore`; PostgreSQL and in-memory implementations |
| Payment state, idempotency records, submission attempts, transitions | Payment Processing (Member 1) | `IPaymentWorkflowStore` implemented by the shared payment record store |
| Biller/service catalog and fee rules | Catalog and Fees module owners | `IPayLinkStore`; catalog and fee services enforce their rules |
| Biller protocol settings and adapter behavior | Biller Integration (Member 3) | `IBillerRegistry` configuration plus adapters; no adapter writes wallet/payment tables directly |
| Callback log, re-query schedule, settlement/reconciliation reports | Biller Integration owns workflow semantics | Integration ports persisted through the shared payment record store |
| Audit records | Audit module owns audit access and search policy | Shared store inserts audit rows in the transaction that changes money or payment state |

The shared database does not mean shared business ownership: a module changes its records through its service/store contract, not by bypassing the owning module's rules.

## Consequences

- Payment state, wallet ledger, audit, and idempotency changes can commit in a single PostgreSQL transaction.
- Mock billers and the in-memory store support local integration tests without changing production ownership.
- A new biller normally adds an adapter and configuration; it does not modify wallet or payment data ownership.
- A future split into services would require a separately reviewed transaction/recovery design; this ADR does not authorize that split.
