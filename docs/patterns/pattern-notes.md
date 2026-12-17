# PayLink – Design Patterns & Folder Mapping

> Pattern-to-folder mapping prepared by **Member 2**. Every path in Section 1 is verified to exist in this repository (`src/PayLink.Api/`). Planned Phase 2 target folders owned by Members 1, 3, and 4 are separated in Section 2 until their branches merge.

## 1. Implemented Patterns (Verified Existing Paths)

| # | Pattern | Module / Feature | Owner | Verified Existing Path | Status |
|---|---|---|---|---|---|
| 1 | **Repository / Store + Pessimistic Row Lock** | Dual PostgreSQL (`SELECT ... FOR UPDATE`) & thread-safe In-Memory persistence with ledger-derived balances and Hard Case #4 concurrency safety | Member 2 | `src/PayLink.Api/Persistence/` (`IPayLinkStore.cs`, `PostgresPayLinkStore.cs`, `InMemoryPayLinkStore.cs`) | Implemented (M2) |
| 2 | **Modular Service Layer + Dependency Injection** | Isolated module boundaries with interface contracts (`IAccountsAndWalletService`, `IBillerCatalogService`, `ISupportService`, `IAuditService`) and Minimal API endpoint groups | Member 2 | `src/PayLink.Api/Modules/AccountsAndWallet/`, `src/PayLink.Api/Modules/BillerCatalog/`, `src/PayLink.Api/Modules/Support/`, `src/PayLink.Api/Modules/Audit/` | Implemented (M2) |
| 3 | **Result Pattern (`OperationResult<T>`) + Centralized Guard Helpers** | Non-exception domain error flow (`400`/`403`/`404`/`409`/`422`), shared role check + denied-attempt auditing (`AuthorizationHelper`), and PII masking (`MaskingHelper`) | Member 2 | `src/PayLink.Api/Shared/` (`CommonTypes.cs`, `AuthorizationHelper.cs`) | Implemented (M2) |
| 4 | **Optimistic Concurrency (Version Token)** | Conflict detection (`409 ConcurrencyConflict`) on `PaymentLimits`, `FeeRules`, and `SystemConfigurations` edits | Member 2 | `src/PayLink.Api/Modules/BillerCatalog/` + `src/PayLink.Api/Persistence/` | Implemented (M2) |
| 5 | **Idempotent Migration Runner** | Ordered, transaction-wrapped SQL migration execution tracked in `SchemaMigrations` | Member 2 | `src/PayLink.Api/Database/` (`DatabaseMigrator.cs`, `Migrations/001`–`005`) | Implemented (M2) |

---

## 2. Planned Phase 2 Patterns (Assigned to Members 1, 3, and 4 — Not Yet Merged Here)

> **Note:** The folders below are Phase 2 target locations assigned to Members 1, 3, and 4. They do **not** exist in this Member 2 repository yet and will be populated when those members' modules are merged.

| # | Pattern | Module / Feature | Owner | Planned Phase 2 Target Folder | Status |
|---|---|---|---|---|---|
| 1 | **State** | Payment Life Cycle (`Initiated` → `FundsHeld` → `SentToBiller` → `Completed`/`Failed`/`Unknown` → `Refunded`/`Rejected`) | Member 1 | `src/PayLink.Api/Modules/Payments/State/` | Planned — Not yet created (M1) |
| 2 | **Chain of Responsibility** | Fraud & Limit Checks (Blocked Account → Single/Daily Limit → Velocity Rule) | Member 1 | `src/PayLink.Api/Modules/FraudChecks/` | Planned — Not yet created (M1) |
| 3 | **Adapter** | Biller Protocol Isolation (`ElectroCoRestAdapter`, `AquaCoSoapAdapter`, `TopUpNetAsyncAdapter`) | Member 3 | `src/PayLink.Api/Modules/BillerIntegration/Adapters/` | Planned — Not yet created (M3) |
| 4 | **Factory** | Biller Adapter Resolution by Biller Code / Protocol | Member 3 | `src/PayLink.Api/Modules/BillerIntegration/Factory/` | Planned — Not yet created (M3) |
| 5 | **Command** | `Unknown` Payment Re-Query Retries (1m, 5m, 15m) | Member 3 | `src/PayLink.Api/Modules/BillerIntegration/Retries/` | Planned — Not yet created (M3) |
| 6 | **Strategy** | Service Fee & Promotion Calculation (`Fixed`, `PercentageWithMin`, `Tiered`, `PromotionZeroFee`) | Member 4 | `src/PayLink.Api/Modules/FeesAndCommissions/Strategies/` | Planned — Not yet created (M4) |
| 7 | **Observer** | Payment State Change → Multi-Channel Notifications (SMS, Push, Email) | Member 4 | `src/PayLink.Api/Modules/Notifications/` | Planned — Not yet created (M4) |

---

## 3. Pattern Notes Template (For M1, M3, M4)

> Copy this structure for each Phase 2 pattern once implemented:

### [Pattern Name] – [Owner]
- **Problem:** What rigidity, coupling, or duplication existed before refactoring?
- **Code before:** Brief snippet or summary of the procedural / conditional code before refactoring.
- **AI refactoring prompt & answer:** Summary of the structured prompt given to the AI and the refactoring it proposed.
- **Your critique of the AI answer:** What was wrong, over-engineered, missing edge cases, or risky?
- **Final code:** Link to the final files in the repository and key design takeaways.

---

## 4. Supporting Architectural Note (Member 2): Pessimistic Row Locking & Ledger-Only Balances

- **Problem:** Storing a mutable `AvailableBalance` column risks drift between balance and ledger entries, and naive read-check-write under parallel payment requests allows negative wallet balances (Hard Case #4).
- **Solution (`src/PayLink.Api/Persistence/`):**
  - `Wallets` stores only identity (`Id`, `AccountId`, `Currency`, `CreatedAtUtc`). Balances are computed exclusively from `SUM(AvailableDelta)` and `SUM(HeldDelta)` in `LedgerEntries`.
  - In `PostgresPayLinkStore.HoldFundsAtomicAsync`, the database transaction acquires `SELECT ... FROM "Wallets" w JOIN "Accounts" a ... FOR UPDATE OF w, a` before evaluating active blocks and summing `LedgerEntries`.
  - In `InMemoryPayLinkStore`, per-wallet `SemaphoreSlim` locks (ordered deterministically by `Guid` when locking both customer and agent wallets in `FinalizeHoldAtomicAsync`) mirror the exact same serialization without deadlocks.
- **Verification:**
  - `WalletConcurrencyHardCase4Tests.ParallelHolds_WhenBalanceCoversOnlyOne_AllowExactlyOneAndNeverGoNegative` (In-Memory: 50 parallel holds of 352.50 EGP on 400.00 EGP → **1 success, 49 rejections, 47.50 EGP remaining, 0 negative balances**).
  - `PostgresIntegrationTests.PostgresStore_HardCase4_ParallelHolds_NeverGoNegative` (Real PostgreSQL: 25 parallel holds with `FOR UPDATE OF w, a` → **1 success, 24 rejections, 47.50 EGP remaining, 1-to-1 `LedgerEntry` ↔ `AuditRecord` verified in DB**).
