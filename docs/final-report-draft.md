# PayLink – Final Project Report (Draft)

> **Draft prepared by:** Member 2 (Requirements Lead & Data/Wallet Owner)
> **Instructions for Team:** Keep total exported PDF length <= **15 pages**. Member 1, Member 3, and Member 4 should fill in the sections marked `[TODO: Member X]` with their measured numbers, ADR summaries, pattern critiques, and CI/load-test results.

---

## 1. Team & Role Rotation

| Phase | Requirements & Product Lead | Architecture Lead | Quality & DevOps Lead |
|---|---|---|---|
| Phase 1 | Member 2 | Member 1 | Member 4 |
| Phase 2 | Member 2 (Wallet, Catalog, Data, Docs) | Member 1 (Payment Core, Fraud, ADRs) | Member 4 (CI/CD, Fees, Notifications, Perf) |

*(Member 3 leads Biller Integration, Mock Servers, ElectroCo v2 Change Request, and Reconciliation.)*

---

## 2. System & Architecture Overview

PayLink is a C# / .NET bill-payment and digital wallet backend backed by PostgreSQL (**20+ domain tables** across versioned SQL migrations `001`–`006`, plus the `SchemaMigrations` tracking table).

- **Style:** Modular monolith with strict module boundaries (`AccountsAndWallet`, `BillerCatalog`, `Support`, `Audit`, `PaymentProcessing`, `FraudChecks`, `BillerIntegration`, `Reconciliation`, `FeesAndCommissions`, `Notifications`).
- **Architecture Decision Records (`/docs/adr/`):** `[TODO: Member 1 — summarize the 3 ADRs (architecture style, module communication, data ownership) and link the 1-page performance/availability/modifiability analysis.]`
- **Event-Driven Evolution:** Moved Notifications onto Redis Streams (`redis:7-alpine` in `docker-compose.yml`, ADR-004). `api` runs with `Notifications__Mode=Publisher` and publishes PII-free payment events (`paymentId`, `accountId`, `state`) to stream `paylink.payment-events`; `notifications-worker` runs the same image with `Notifications__Mode=Consumer` in consumer group `notifications`, dispatching SMS/Push observers and retrying failures independently so provider outages never block payment throughput.

### Database, Data Integrity & Optional Scope (Member 2)
- **SQL Migrations (`001`–`006`):** Verified on disk in `src/PayLink.Api/Database/Migrations/` and executed idempotently by `DatabaseMigrator.cs`.
- **Ledger-only truth:** `Wallets` stores no balance column; `AvailableBalance` and `HeldBalance` are always summed from immutable `LedgerEntries`.
- **Append-only triggers:** PostgreSQL triggers `TR_LedgerEntries_Immutable` and `TR_AuditRecords_Immutable` block any `UPDATE` or `DELETE` at the database level (verified by real PostgreSQL integration tests).
- **Hard Case #4 (Concurrency / Zero Negative Balance):** `PostgresPayLinkStore.HoldFundsAtomicAsync` acquires `SELECT ... FROM "Wallets" w JOIN "Accounts" a ... FOR UPDATE OF w, a` inside an ACID transaction before checking active blocks, summing `LedgerEntries`, and inserting the `Hold` entry + 1-to-1 `AuditRecord`. Multi-wallet finalization (`FinalizeHoldAtomicAsync`) locks customer and agent wallets in ascending UUID order to prevent deadlocks.
- **FR-27 & FR-28 (`Could` Scope Decision — Implemented):** Both optional `Could` requirements are implemented:
  - **FR-27 (Customer Refund Request & Support Approval):** `POST /api/v1/payments/{reference}/refund-request` (Customer), `GET /api/v1/support/refund-requests` (Support/Admin), and `POST /api/v1/support/payments/{reference}/refund` (Support/Admin approval + ledger refund + request status transition to `Approved`).
  - **FR-28 (Admin Daily Operational Totals):** `GET /api/v1/admin/reports/daily-totals?date=YYYY-MM-DD` returns payment counts, completed volume, fee income, agent commissions, and failure counts grouped by biller for a Cairo calendar day (`Admin` only; unauthorized requests are audited).
- **OpenAPI:** Interactive Swagger UI at `/swagger` and OpenAPI v1 spec at `/swagger/v1/swagger.json` covering all REST endpoints.

---

## 3. Design Patterns Catalogue

*(See `docs/patterns/pattern-notes.md` for full code-before / prompt / critique / final-code notes.)*

| Pattern | Owner | Module & Folder | Why it fits |
|---|---|---|---|
| Enum/transition-table state machine (not GoF State Pattern) | Member 1 | `Payments/PaymentState.cs` and persistence `MoveAsync` | Documented in `docs/patterns/chain-of-responsibility-and-state.md` |
| Chain of Responsibility | Member 1 | `Payments/FraudChecks.cs` with persistence-supplied counters | Documented in `docs/patterns/chain-of-responsibility-and-state.md` |
| Adapter | Member 3 | `src/PayLink.Api/BillerIntegration/Adapters/` | `[TODO: M3]` |
| Factory | Member 3 | `src/PayLink.Api/BillerIntegration/Gateway/BillerAdapterFactory.cs` | `[TODO: M3]` |
| Command | Member 3 | `src/PayLink.Api/BillerIntegration/Requery/` | `[TODO: M3]` |
| Strategy | Member 4 | `src/PayLink.Api/Modules/FeesAndCommissions/Strategies/` | Encapsulates `Fixed`, `PercentageWithMin`, `Tiered`, and `Promotion` fee rules as pure, config-driven `IFeeStrategy` classes without branching in endpoints. |
| Observer | Member 4 | `src/PayLink.Api/Modules/Notifications/` | Decouples payment state transitions from SMS/Push delivery (`IPaymentEventSubject` / `ChannelNotificationObserver`) so one failing channel never blocks payments or other observers. |
| Repository / Store + Pessimistic Row Lock | Member 2 | `src/PayLink.Api/Persistence/` (`IPayLinkStore.cs`, `PostgresPayLinkStore.cs`, `InMemoryPayLinkStore.cs`) | Abstracts PostgreSQL (`SELECT ... FOR UPDATE`) and thread-safe in-memory storage behind one contract while guaranteeing Hard Case #4 concurrency safety. |

---

## 4. ElectroCo v2 Change Request (Modifiability Proof)

`[TODO: Member 3 — list exact files changed for ElectroCo v2 (pounds -> piasters, renamed fields, request signing) and git diff proof that AccountsAndWallet, BillerCatalog, PaymentProcessing, Fees, and Notifications remained untouched.]`

---

## 5. Testing, Hard Cases & Coverage Results

### 5.1 Hard Cases (Section 2.7)

| # | Hard Case | Owner | Test Method & Verified Outcome |
|---|---|---|---|
| 1 | Duplicate request (idempotency) | M1 | `[TODO: M1]` |
| 2 | ElectroCo 12s timeout -> `Unknown` | M3 | `[TODO: M3]` |
| 3 | AquaCo refusal -> `Failed` + refund + SMS | M3 | `[TODO: M3]` |
| 4 | Concurrent payments from same wallet (balance covers 1) | M2 | `WalletConcurrencyHardCase4Tests.ParallelHolds_WhenBalanceCoversOnlyOne_AllowExactlyOneAndNeverGoNegative` (In-Memory, 50 parallel holds: **1 succeeded, 49 rejected, 47.50 EGP remaining, 0 negative balances**) and `PostgresIntegrationTests.PostgresStore_HardCase4_ParallelHolds_NeverGoNegative` (Real PostgreSQL with `FOR UPDATE OF w, a`, 25 parallel holds: **1 succeeded, 24 rejected, 47.50 EGP remaining, 1-to-1 ledger/audit verified**). |
| 5 | SMS provider down -> payment completes, 3 retries, Undelivered | M4 | `HardCase5Tests` (`tests/PayLink.Tests/Notifications/HardCase5Tests.cs`) & `NotificationRetryTests` — payment completes without blocking; SMS observer retries 3 times via `NotificationDelivery.Decide` and marks `Undelivered` with no fallback to Push, while Push succeeds independently. |
| 6 | Duplicate TopUpNet callback | M3 | `[TODO: M3]` |
| 7 | Settlement file lists payment PayLink marked `Failed` | M3 | `[TODO: M3]` |
| 8 | Add new biller with zero core module edits | M3 | `[TODO: M3]` |

### 5.2 Coverage & Performance Numbers
- **Member 2 Unit & Integration Suites (`tests/PayLink.Tests/`):**
  - **In-Memory Unit, Concurrency & API Integration Tests:** Cover `AccountsAndWalletTests`, `BillerCatalogAndConfigTests`, `SupportAndAuditTests` (including FR-27 customer refund requests and FR-28 daily totals), `WalletConcurrencyHardCase4Tests`, and `ApiIntegrationTests`.
  - **Real PostgreSQL Integration Tests (`PostgresIntegrationTests.cs` + `PostgresTestFixture.cs`):** Exercise `DatabaseMigrator` idempotency across migrations and PostgreSQL append-only triggers (`TR_LedgerEntries_Immutable`, `TR_AuditRecords_Immutable`), `PostgresPayLinkStore` CRUD/holds/finalization/releases/optimistic concurrency, Hard Case #4 row locking (`FOR UPDATE OF w, a`), FR-27/FR-28 persistence, and full HTTP API integration via `WebApplicationFactory<Program>` against a live PostgreSQL 16 instance.
- **CI Domain Coverage:** **87.94%** line coverage (`5860/6664` lines via `dotnet test --configuration Release --settings tests/coverage.runsettings --collect:"XPlat Code Coverage"` — **242/242** `PayLink.Tests` passing + **121/121** mock tests passing, 0 failed, 0 skipped, exceeding the 70% threshold).
- **Load Test (100 payments/sec for 1 minute):** **6,000/6,000** payments completed at `100.00 iters/s` (`87.3/s` overall including setup/teardown), **0** dropped iterations, **100.00%** completed (**0.00%** error rate), **p50 = 256 ms**, **p95 = 304 ms**, **max = 568 ms**, and **1,500/1,500** wallets verified with **0** negative balances, **0** double charges, and **0** stuck holds.

---

## 6. CI/CD Pipeline & Deployment Comparison

- **Pipeline:** `.github/workflows/ci.yml` runs `dotnet restore`, `dotnet format --verify-no-changes`, `dotnet build -c Release`, `dotnet test` across all 4 solution test projects (`PayLink.Tests`, `AquaCo.Mock.Tests`, `ElectroCo.Mock.Tests`, `TopUpNet.Mock.Tests`), `tests/coverage.runsettings` + Python Cobertura parser enforcing `>= 70%` domain line coverage, full Docker Compose build + `scripts/healthcheck.sh` + `scripts/smoke-test.sh`, and `deploy-main` via `scripts/deploy.sh` (which tracks `.deploy/current` and `.deploy/previous` and auto-rolls back on healthcheck failure). Manual rollback and load-test workflows live in `.github/workflows/rollback.yml` and `.github/workflows/performance.yml`.
- **Deployment Comparison (Local vs. VM vs. Managed Container Service):** See `docs/deployment-comparison.md`. Local Compose costs **\$0/mo** (best for course/demo); a single Linux VM running Compose costs **\$24–33/mo** (DigitalOcean `s-2vcpu-4gb` / AWS `t3.medium`, best for pilot); Managed Containers + Managed PostgreSQL & Redis cost **\$66–131/mo** (best for production HA, multi-AZ failover, and horizontal scaling).

---

## 7. Lessons Learned About AI (With Prompt Log Numbers)

### Summary Metrics from `docs/prompt-log.md`
- **Member 2 entries:** 5 logged prompts — **1 accepted as-is**, **3 fixed after testing/review**, **1 rejected**.
- **Team totals:** `[TODO: M1/M3/M4 — update totals once all members append their Phase 2 prompt log entries.]`

### Key Lessons (Member 2)
1. **Database & driver nuances need real verification:** AI initially generated `TIMESTAMP(3) WITHOUT TIME ZONE` and a check constraint `DailyLimitAmount >= MaxPaymentAmount`. Testing caught that Npgsql 9 rejects `DateTimeKind.Utc` on `timestamp without time zone` and that Basic accounts legitimately have `DailyLimitAmount (5,000) < MaxPaymentAmount (10,000)`.
2. **SDK / ecosystem assumptions must be checked:** AI suggested `.NET 10`-only `Microsoft.AspNetCore.OpenApi`, which was rejected in favor of `Swashbuckle.AspNetCore` so both `.NET 8` local environments and `.NET 10` CI/Docker work identically.
3. **AI-written duplication needs manual cleanup:** Initial service drafts repeated role checks and denied-attempt auditing across 4 modules; we extracted `AuthorizationHelper.RequireRoleAsync` into a single shared helper.
