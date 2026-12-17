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

PayLink is a C# / .NET bill-payment and digital wallet backend backed by PostgreSQL (**20 domain tables** across **5 versioned SQL migrations**, plus the `SchemaMigrations` tracking table).

- **Style:** Modular monolith with strict module boundaries.
  - **Implemented (Member 2):** `AccountsAndWallet`, `BillerCatalog`, `Support`, `Audit` (under `src/PayLink.Api/Modules/`).
  - **Planned Phase 2 Modules (Pending Merge):** `[M1: PaymentProcessing, FraudChecks]`, `[M3: BillerIntegration, Reconciliation]`, `[M4: FeesAndCommissions, Notifications]`.
- **Architecture Decision Records (`/docs/adr/` — planned M1):** `[TODO: Member 1 — add /docs/adr/, summarize the 3 ADRs (architecture style, module communication, data ownership), and link the 1-page performance/availability/modifiability analysis.]`
- **Event-Driven Evolution:** `[TODO: Member 4 / Member 1 — describe moving Notifications and Reconciliation onto the message broker/event bus in docker-compose.]`

### Database, Data Integrity & Optional Scope (Member 2)
- **5 SQL Migrations (`001`–`005`) / 20 Relational Tables:** Verified on disk in `src/PayLink.Api/Database/Migrations/` and executed idempotently by `DatabaseMigrator.cs`:
  1. `001_initial_accounts_wallet_audit.sql` — `Users`, `Accounts`, `Wallets`, `AccountBlocks` (4 tables)
  2. `002_biller_catalog_and_config.sql` — `Billers`, `Services`, `FeeRules`, `Promotions`, `PaymentLimits`, `SystemConfigurations` (6 tables)
  3. `003_payments_ledger_audit_notifications.sql` — `Payments`, `LedgerEntries`, `AuditRecords`, `PaymentStateTransitions`, `PaymentSubmissionAttempts`, `PaymentAttempts`, `IdempotencyRecords`, `Notifications`, `NotificationAttempts` + append-only triggers (9 tables)
  4. `004_seed_initial_data.sql` — Initial limits, system configuration, 4 billers, 4 services, 4 fee rules, 4 demo users
  5. `005_refund_requests.sql` — `RefundRequests` table + unique pending-request index for FR-27 (1 table)
- **Ledger-only truth:** `Wallets` stores no balance column; `AvailableBalance` and `HeldBalance` are always summed from immutable `LedgerEntries`.
- **Append-only triggers:** PostgreSQL triggers `TR_LedgerEntries_Immutable` and `TR_AuditRecords_Immutable` block any `UPDATE` or `DELETE` at the database level (verified by real PostgreSQL integration tests).
- **Hard Case #4 (Concurrency / Zero Negative Balance):** `PostgresPayLinkStore.HoldFundsAtomicAsync` acquires `SELECT ... FROM "Wallets" w JOIN "Accounts" a ... FOR UPDATE OF w, a` inside an ACID transaction before checking active blocks, summing `LedgerEntries`, and inserting the `Hold` entry + 1-to-1 `AuditRecord`. Multi-wallet finalization (`FinalizeHoldAtomicAsync`) locks customer and agent wallets in ascending UUID order to prevent deadlocks.
- **FR-27 & FR-28 (`Could` Scope Decision — Implemented):** Both optional `Could` requirements are implemented rather than deferred:
  - **FR-27 (Customer Refund Request & Support Approval):** `POST /api/v1/payments/{reference}/refund-request` (Customer), `GET /api/v1/support/refund-requests` (Support/Admin), and `POST /api/v1/support/payments/{reference}/refund` (Support/Admin approval + ledger refund + request status transition to `Approved`).
  - **FR-28 (Admin Daily Operational Totals):** `GET /api/v1/admin/reports/daily-totals?date=YYYY-MM-DD` returns payment counts, completed volume, fee income, agent commissions, and failure counts grouped by biller for a Cairo calendar day (`Admin` only; unauthorized requests are audited).
- **OpenAPI:** Interactive Swagger UI at `/swagger` and OpenAPI v1 spec at `/swagger/v1/swagger.json` covering all Member 2 REST endpoints.

---

## 3. Design Patterns Catalogue

*(See `docs/patterns/pattern-notes.md` for verified folder mappings and pattern notes.)*

### 3.1 Implemented Patterns (Verified Existing Paths in Repository)

| Pattern | Owner | Verified Module & Path | Why it fits |
|---|---|---|---|
| Repository / Store + Pessimistic Row Lock | Member 2 | `src/PayLink.Api/Persistence/` (`IPayLinkStore.cs`, `PostgresPayLinkStore.cs`, `InMemoryPayLinkStore.cs`) | Abstracts PostgreSQL (`SELECT ... FOR UPDATE`) and thread-safe in-memory storage behind one contract while guaranteeing Hard Case #4 concurrency safety. |
| Modular Service Layer + Dependency Injection | Member 2 | `src/PayLink.Api/Modules/AccountsAndWallet/`, `src/PayLink.Api/Modules/BillerCatalog/`, `src/PayLink.Api/Modules/Support/`, `src/PayLink.Api/Modules/Audit/` | Enforces strict module boundaries via service interfaces (`IAccountsAndWalletService`, `IBillerCatalogService`, `ISupportService`, `IAuditService`) and Minimal API endpoint groups. |
| Result Pattern + Shared Guard Helpers | Member 2 | `src/PayLink.Api/Shared/` (`CommonTypes.cs`, `AuthorizationHelper.cs`) | Models expected rejections (`OperationResult<T>`) without exception overhead and centralizes role authorization, denied-attempt auditing, and PII masking. |
| Optimistic Concurrency (Version Token) | Member 2 | `src/PayLink.Api/Modules/BillerCatalog/` + `src/PayLink.Api/Persistence/` | Prevents silent overwrites (`409 ConcurrencyConflict`) when two admins concurrently update limits, fee rules, or system config. |
| Idempotent Migration Runner | Member 2 | `src/PayLink.Api/Database/` (`DatabaseMigrator.cs`, `Migrations/`) | Applies ordered `.sql` scripts (`001`–`005`) transactionally and tracks applied versions in `SchemaMigrations`. |

### 3.2 Planned Phase 2 Patterns (Assigned to Members 1, 3, and 4 — Pending Merge)

> These target folders do **not** exist in the Member 2 repository yet and will be added when Members 1, 3, and 4 merge their modules:

| Pattern | Owner | Planned Phase 2 Target Folder | Why it fits |
|---|---|---|---|
| State | Member 1 | `src/PayLink.Api/Modules/Payments/State/` *(not yet created)* | `[TODO: M1]` |
| Chain of Responsibility | Member 1 | `src/PayLink.Api/Modules/FraudChecks/` *(not yet created)* | `[TODO: M1]` |
| Adapter | Member 3 | `src/PayLink.Api/Modules/BillerIntegration/Adapters/` *(not yet created)* | `[TODO: M3]` |
| Factory | Member 3 | `src/PayLink.Api/Modules/BillerIntegration/Factory/` *(not yet created)* | `[TODO: M3]` |
| Command | Member 3 | `src/PayLink.Api/Modules/BillerIntegration/Retries/` *(not yet created)* | `[TODO: M3]` |
| Strategy | Member 4 | `src/PayLink.Api/Modules/FeesAndCommissions/Strategies/` *(not yet created)* | `[TODO: M4]` |
| Observer | Member 4 | `src/PayLink.Api/Modules/Notifications/` *(not yet created)* | `[TODO: M4]` |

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
| 5 | SMS provider down -> payment completes, 3 retries, Undelivered | M4 | `[TODO: M4]` |
| 6 | Duplicate TopUpNet callback | M3 | `[TODO: M3]` |
| 7 | Settlement file lists payment PayLink marked `Failed` | M3 | `[TODO: M3]` |
| 8 | Add new biller with zero core module edits | M3 | `[TODO: M3]` |

### 5.2 Coverage & Performance Numbers
- **Member 2 Unit & Integration Suites (`tests/PayLink.Tests/`):**
  - **In-Memory Unit, Concurrency & API Integration Tests:** Cover `AccountsAndWalletTests`, `BillerCatalogAndConfigTests`, `SupportAndAuditTests` (including FR-27 customer refund requests and FR-28 daily totals), `WalletConcurrencyHardCase4Tests`, and `ApiIntegrationTests`.
  - **Real PostgreSQL Integration Tests (`PostgresIntegrationTests.cs` + `PostgresTestFixture.cs`):** Exercise `DatabaseMigrator` idempotency across all 5 migrations (`001`–`005`) and 20 domain tables, PostgreSQL append-only triggers (`TR_LedgerEntries_Immutable`, `TR_AuditRecords_Immutable`), `PostgresPayLinkStore` CRUD/holds/finalization/releases/optimistic concurrency, Hard Case #4 row locking (`FOR UPDATE OF w, a`), FR-27/FR-28 persistence, and full HTTP API integration via `WebApplicationFactory<Program>` against a live PostgreSQL 16 instance (wired in `.github/workflows/ci.yml`).
- **CI Domain Coverage:** `[TODO: Member 4 — paste final CI coverage % >= 70% from CI run]`
- **Load Test (100 payments/sec for 1 minute):** `[TODO: Member 4 — paste measured RPS, p95 latency, and error rate < 1%]`

---

## 6. CI/CD Pipeline & Deployment Comparison

- **Pipeline:** `[TODO: Member 4 — summarize build, lint, test, coverage, image build, local deploy, health check, and rollback step.]`
- **Deployment Comparison (Local vs. VM vs. Managed Container Service):** `[TODO: Member 4 — summarize cost, scaling, and risk table.]`

---

## 7. Lessons Learned About AI (With Prompt Log Numbers)

### Summary Metrics from `docs/prompt-log.md`
- **Member 2 entries:** 5 logged prompts — **1 accepted as-is**, **3 fixed after testing/review**, **1 rejected**.
- **Team totals:** `[TODO: M1/M3/M4 — update totals once all members append their Phase 2 prompt log entries.]`

### Key Lessons (Member 2)
1. **Database & driver nuances need real verification:** AI initially generated `TIMESTAMP(3) WITHOUT TIME ZONE` and a check constraint `DailyLimitAmount >= MaxPaymentAmount`. Testing caught that Npgsql 9 rejects `DateTimeKind.Utc` on `timestamp without time zone` and that Basic accounts legitimately have `DailyLimitAmount (5,000) < MaxPaymentAmount (10,000)`.
2. **SDK / ecosystem assumptions must be checked:** AI suggested `.NET 10`-only `Microsoft.AspNetCore.OpenApi`, which was rejected in favor of `Swashbuckle.AspNetCore` so both `.NET 8` local environments and `.NET 10` CI/Docker work identically.
3. **AI-written duplication needs manual cleanup:** Initial service drafts repeated role checks and denied-attempt auditing across 4 modules; we extracted `AuthorizationHelper.RequireRoleAsync` into a single shared helper.
4. **Where AI helped most:** Generating the migration boilerplate matching our ERD, structuring OpenAPI endpoint metadata, and scaffolding parallel `TaskCompletionSource` barrier tests for Hard Case #4.
