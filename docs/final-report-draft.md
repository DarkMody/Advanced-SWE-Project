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
- **Event-Driven Evolution:** `[TODO: Member 4 / Member 1 — describe moving Notifications and Reconciliation onto the message broker/event bus in docker-compose.]`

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
| Enum/transition-table state machine (not GoF State Pattern) | Member 1 | `Payments/PaymentState.cs` and persistence `MoveAsync` | Documented in `docs/patterns/chain-of-responsibility-and-state.md` |
| Chain of Responsibility | Member 1 | `Payments/FraudChecks.cs` with persistence-supplied counters | Documented in `docs/patterns/chain-of-responsibility-and-state.md` |
| Adapter | Member 3 | `Modules/BillerIntegration/Adapters/` | `[TODO: M3]` |
| Factory | Member 3 | `Modules/BillerIntegration/Factory/` | `[TODO: M3]` |
| Command | Member 3 | `Modules/BillerIntegration/Retries/` | `[TODO: M3]` |
| Strategy | Member 4 | `Modules/FeesAndCommissions/Strategies/` | `[TODO: M4]` |
| Observer | Member 4 | `Modules/Notifications/` | `[TODO: M4]` |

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
| 5 | SMS provider down -> payment completes, 3 retries, Undelivered | M4 | `[TODO: M4]` |
| 6 | Duplicate TopUpNet callback | M3 | `[TODO: M3]` |
| 7 | Settlement file lists payment PayLink marked `Failed` | M3 | `[TODO: M3]` |
| 8 | Add new biller with zero core module edits | M3 | `[TODO: M3]` |

### 5.2 Coverage & Performance Numbers
- **Member 2 Unit & Integration Suite:** **14/14** tests passing (`0` warnings, `0` errors), **85.2%** line coverage across domain/service modules and the in-memory transactional store (`50.7%` across the full assembly including `PostgresPayLinkStore` and `DatabaseMigrator`, which require a live PostgreSQL instance); 100% 1-to-1 `LedgerEntry` ↔ `AuditRecord` invariant asserted across all wallet tests.
- **CI Domain Coverage:** `[TODO: Member 4 — paste final CI coverage % >= 70%]`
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
4. **Where AI helped most:** Generating the 19-table migration boilerplate matching our ERD, structuring OpenAPI endpoint metadata, and scaffolding parallel `TaskCompletionSource` barrier tests for Hard Case #4.
