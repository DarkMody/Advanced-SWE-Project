# PayLink – Design Patterns & Folder Mapping

> Pattern-to-folder mapping table prepared by **Member 2**. Each owner completes their pattern note (problem, code before, AI refactoring prompt & answer, critique, final code).

## 1. Pattern-to-Folder Mapping Table

The rubric's five-pattern requirement is met by **six GoF patterns actually implemented** below. The payment lifecycle state machine is documented separately and is not counted as a GoF State Pattern.

| # | Pattern | Module / Feature | Owner | Target Folder / Namespace | Status |
|---|---|---|---|---|---|
| 1 | **Chain of Responsibility** | Fraud & Limit Checks (Blocked Account → Single/Daily Limit → Velocity Rule) | Member 1 | `src/PayLink.Api/Payments/FraudChecks.cs` | Implemented + reviewed |
| 2 | **Adapter** | Protocol isolation for ElectroCo REST, AquaCo SOAP/XML and TopUpNet asynchronous REST | Member 3 | `src/PayLink.Api/BillerIntegration/Adapters/` | Implemented + reviewed |
| 3 | **Factory** | Resolve one biller adapter by code through DI discovery | Member 3 | `src/PayLink.Api/BillerIntegration/Gateway/BillerAdapterFactory.cs` | Implemented + reviewed |
| 4 | **Command** | Persisted Unknown / callback re-query commands (1m, 5m, 15m) | Member 3 | `src/PayLink.Api/BillerIntegration/Requery/` | Implemented + reviewed |
| 5 | **Strategy** | Fixed, percentage-with-minimum, tiered and promotion fee calculation | Member 4 | `src/PayLink.Api/Modules/FeesAndCommissions/Strategies/` | Implemented + reviewed |
| 6 | **Observer** | Payment state change → SMS, Push and optional Email notifications | Member 4 | `src/PayLink.Api/Modules/Notifications/` | Implemented + reviewed |
| — | *Domain implementation (not counted):* **finite-state machine** | Payment lifecycle transition table | Member 1 | `src/PayLink.Api/Payments/PaymentStatePolicy.cs`, persistence `MoveAsync` methods | Implemented + explicitly distinguished from GoF State |
| — | *Supporting pattern:* **Repository / Store + pessimistic row lock** | Ledger-derived wallet balance and Hard Case #4 | Member 2 | `src/PayLink.Api/Persistence/` | Implemented |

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
