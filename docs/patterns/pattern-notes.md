# PayLink – Design Patterns & Folder Mapping

> Pattern-to-folder mapping table prepared by **Member 2**. Each owner completes their pattern note (problem, code before, AI refactoring prompt & answer, critique, final code).

## 1. Pattern-to-Folder Mapping Table

| # | Pattern | Module / Feature | Owner | Target Folder / Namespace | Status |
|---|---|---|---|---|---|
| 1 | **State machine (enum + transition table)** | Payment life cycle (`Initiated` → `FundsHeld` → `SentToBiller` → `Completed`/`Failed`/`Unknown` → `Refunded`/`Rejected`); not GoF State Pattern | Member 1 | `src/PayLink.Api/Payments/PaymentState.cs`, persistence `MoveAsync` methods | Documented (M1) |
| 2 | **Chain of Responsibility** | Fraud & Limit Checks (Blocked Account → Single/Daily Limit → Velocity Rule) | Member 1 | `src/PayLink.Api/Payments/FraudChecks.cs`; attempt counts are supplied by persistence | Documented (M1) |
| 3 | **Adapter** | Biller Protocol Isolation (`ElectroCoRestAdapter`, `AquaCoSoapAdapter`, `TopUpNetAsyncAdapter`) | Member 3 | `src/PayLink.Api/BillerIntegration/Adapters/` | Documented (M3) |
| 4 | **Factory** | Biller Adapter Resolution by Biller Code / Protocol | Member 3 | `src/PayLink.Api/BillerIntegration/Gateway/BillerAdapterFactory.cs` | Documented (M3) |
| 5 | **Command** | `Unknown` Payment Re-Query Retries (1m, 5m, 15m) | Member 3 | `src/PayLink.Api/BillerIntegration/Requery/` | Documented (M3) |
| 6 | **Strategy** | Service Fee & Promotion Calculation (`Fixed`, `PercentageWithMin`, `Tiered`, `PromotionZeroFee`) | Member 4 | `src/PayLink.Api/Modules/FeesAndCommissions/Strategies/` | Documented (M4) |
| 7 | **Observer** | Payment State Change → Multi-Channel Notifications (SMS, Push, Email) | Member 4 | `src/PayLink.Api/Modules/Notifications/` | Documented (M4) |
| — | *Supporting Pattern:* **Repository / Store + Pessimistic Row Lock** | Ledger-derived wallet balance & Hard Case #4 concurrency protection | Member 2 | `src/PayLink.Api/Persistence/` (`IPayLinkStore`, `PostgresPayLinkStore`, `InMemoryPayLinkStore`) | Implemented (M2) |

---

## 2. Pattern Notes (Template for M1, M3, M4)

Member 1's current review, alternatives, and implementation limitations are in [chain-of-responsibility-and-state.md](chain-of-responsibility-and-state.md). The payment lifecycle is a transition-table state machine, despite the earlier “State” label in this table.

> Copy this structure for each of the 6 core patterns above (minimum 5 required by rubric):

### [Pattern Name] – [Owner]
- **Problem:** What rigidity, coupling, or duplication existed before refactoring?
- **Code before:** Brief snippet or summary of the procedural / conditional code before refactoring.
- **AI refactoring prompt & answer:** Summary of the structured prompt given to the AI and the refactoring it proposed.
- **Your critique of the AI answer:** What was wrong, over-engineered, missing edge cases, or risky?
- **Final code:** Link to the final files in the repository and key design takeaways.

---

## 3. Supporting Architectural Note (Member 2): Pessimistic Row Locking & Ledger-Only Balances

- **Problem:** Storing a mutable `AvailableBalance` column risks drift between balance and ledger entries, and naive read-check-write under parallel payment requests allows negative wallet balances (Hard Case #4).
- **Solution (`src/PayLink.Api/Persistence/`):**
  - `Wallets` stores only identity (`Id`, `AccountId`, `Currency`, `CreatedAtUtc`). Balances are computed exclusively from `SUM(AvailableDelta)` and `SUM(HeldDelta)` in `LedgerEntries`.
  - In `PostgresPayLinkStore.HoldFundsAtomicAsync`, the database transaction acquires `SELECT ... FROM "Wallets" w JOIN "Accounts" a ... FOR UPDATE OF w, a` before evaluating active blocks and summing `LedgerEntries`.
  - In `InMemoryPayLinkStore`, per-wallet `SemaphoreSlim` locks (ordered deterministically by `Guid` when locking both customer and agent wallets in `FinalizeHoldAtomicAsync`) mirror the exact same serialization without deadlocks.
- **Verification:**
  - `WalletConcurrencyHardCase4Tests.ParallelHolds_WhenBalanceCoversOnlyOne_AllowExactlyOneAndNeverGoNegative` (In-Memory: 50 parallel holds of 352.50 EGP on 400.00 EGP → **1 success, 49 rejections, 47.50 EGP remaining, 0 negative balances**).
  - `PostgresIntegrationTests.PostgresStore_HardCase4_ParallelHolds_NeverGoNegative` (Real PostgreSQL: 25 parallel holds with `FOR UPDATE OF w, a` → **1 success, 24 rejections, 47.50 EGP remaining, 1-to-1 `LedgerEntry` ↔ `AuditRecord` verified in DB**).
