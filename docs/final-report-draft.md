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

PayLink is a C# / .NET bill-payment and digital wallet backend backed by PostgreSQL (19 tables across 4 versioned SQL migrations).

- **Style:** Modular monolith with strict module boundaries (`AccountsAndWallet`, `BillerCatalog`, `Support`, `Audit`, plus `[M1: PaymentProcessing, FraudChecks]`, `[M3: BillerIntegration, Reconciliation]`, `[M4: FeesAndCommissions, Notifications]`).
- **Architecture Decision Records (`/docs/adr/`):** `[TODO: Member 1 — summarize the 3 ADRs (architecture style, module communication, data ownership) and link the 1-page performance/availability/modifiability analysis.]`
- **Event-Driven Evolution:** Moved Notifications onto Redis Streams (`redis:7-alpine` in `docker-compose.yml`, ADR-004). `api` runs with `Notifications__Mode=Publisher` and publishes PII-free payment events (`paymentId`, `accountId`, `state`) to stream `paylink.payment-events`; `notifications-worker` runs the same image with `Notifications__Mode=Consumer` in consumer group `notifications`, dispatching SMS/Push observers and retrying failures independently so biller/provider outages never block payment throughput.

### Database & Data Integrity (Member 2)
- **19 relational tables** matching `docs/design/04_PayLink_ERD.puml` managed via idempotent SQL scripts in `src/PayLink.Api/Database/Migrations/` (`001`–`004`).
- **Ledger-only truth:** `Wallets` stores no balance column; `AvailableBalance` and `HeldBalance` are always summed from immutable `LedgerEntries`.
- **Append-only triggers:** PostgreSQL trigger `TR_LedgerEntries_Immutable` and `TR_AuditRecords_Immutable` block any `UPDATE` or `DELETE` at the database level.
- **Hard Case #4 (Concurrency / Zero Negative Balance):** `PostgresPayLinkStore.HoldFundsAtomicAsync` acquires `SELECT ... FROM "Wallets" ... FOR UPDATE` inside an ACID transaction before checking active blocks, summing `LedgerEntries`, and inserting the `Hold` entry + 1-to-1 `AuditRecord`. Multi-wallet finalization (`FinalizeHoldAtomicAsync`) locks customer and agent wallets in ascending UUID order to prevent deadlocks.
- **OpenAPI:** Interactive Swagger UI at `/swagger` and OpenAPI v1 spec at `/swagger/v1/swagger.json` covering 26+ REST endpoints.

---

## 3. Design Patterns Catalogue

*(See `docs/patterns/pattern-notes.md` for full code-before / prompt / critique / final-code notes.)*

| Pattern | Owner | Module & Folder | Why it fits |
|---|---|---|---|
| State | Member 1 | `Modules/Payments/State/` | `[TODO: M1]` |
| Chain of Responsibility | Member 1 | `Modules/FraudChecks/` | `[TODO: M1]` |
| Adapter | Member 3 | `Modules/BillerIntegration/Adapters/` | `[TODO: M3]` |
| Factory | Member 3 | `Modules/BillerIntegration/Factory/` | `[TODO: M3]` |
| Command | Member 3 | `Modules/BillerIntegration/Retries/` | `[TODO: M3]` |
| Strategy | Member 4 | `Modules/FeesAndCommissions/Strategies/` | Encapsulates `Fixed`, `PercentageWithMin`, `Tiered`, and `Promotion` fee rules as pure, config-driven `IFeeStrategy` classes without branching in endpoints. |
| Observer | Member 4 | `Modules/Notifications/` | Decouples payment state transitions from SMS/Push delivery (`IPaymentEventSubject` / `ChannelNotificationObserver`) so one failing channel never blocks payments or other observers. |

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
| 4 | Concurrent payments from same wallet (balance covers 1) | M2 | `WalletConcurrencyHardCase4Tests.ParallelHolds_WhenBalanceCoversOnlyOne_AllowExactlyOneAndNeverGoNegative` — 50 parallel holds of 352.50 EGP on 400.00 EGP balance: **1 succeeded, 49 rejected (`InsufficientFunds`), 47.50 EGP remaining, 0 negative balances**. |
| 5 | SMS provider down -> payment completes, 3 retries, Undelivered | M4 | `HardCase5Tests` (`tests/PayLink.Tests/Notifications/HardCase5Tests.cs`) & `NotificationRetryTests` — payment completes without blocking; SMS observer retries 3 times via `NotificationDelivery.Decide` and marks `Undelivered` with no fallback to Push, while Push succeeds independently. |
| 6 | Duplicate TopUpNet callback | M3 | `[TODO: M3]` |
| 7 | Settlement file lists payment PayLink marked `Failed` | M3 | `[TODO: M3]` |
| 8 | Add new biller with zero core module edits | M3 | `[TODO: M3]` |

### 5.2 Coverage & Performance Numbers
- **Member 2 Unit & Integration Suite:** **14/14** tests passing (`0` warnings, `0` errors), **85.2%** line coverage across domain/service modules and the in-memory transactional store (`50.7%` across the full assembly including `PostgresPayLinkStore` and `DatabaseMigrator`, which require a live PostgreSQL instance); 100% 1-to-1 `LedgerEntry` ↔ `AuditRecord` invariant asserted across all wallet tests.
- **CI Domain Coverage:** **87.94%** line coverage (`5860/6664` lines via `dotnet test --configuration Release --settings tests/coverage.runsettings --collect:"XPlat Code Coverage"` — **242/242** tests passing, 0 failed, 0 skipped, exceeding the 70% threshold).
- **Load Test (100 payments/sec for 1 minute):** **6,000/6,000** payments completed at `100.00 iters/s` (`87.3/s` overall including setup/teardown), **0** dropped iterations, **100.00%** completed (**0.00%** error rate), **p50 = 256 ms**, **p95 = 304 ms**, **max = 568 ms**, and **1,500/1,500** wallets verified with **0** negative balances, **0** double charges, and **0** stuck holds.

---

## 6. CI/CD Pipeline & Deployment Comparison

- **Pipeline:** `.github/workflows/ci.yml` runs `dotnet restore`, `dotnet format --verify-no-changes`, `dotnet build -c Release`, `dotnet test` with `tests/coverage.runsettings` + Python Cobertura parser enforcing `>= 70%` domain line coverage, full Docker Compose build + `scripts/healthcheck.sh` + `scripts/smoke-test.sh`, and `deploy-main` via `scripts/deploy.sh` (which tracks `.deploy/current` and `.deploy/previous` and auto-rolls back on healthcheck failure). Manual rollback and load-test workflows live in `.github/workflows/rollback.yml` and `.github/workflows/performance.yml`.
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
4. **Where AI helped most:** Generating the 19-table migration boilerplate matching our ERD, structuring OpenAPI endpoint metadata, and scaffolding parallel `TaskCompletionSource` barrier tests for Hard Case #4.
