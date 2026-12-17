# Open questions and what is still missing

Every question has a default (what the code does today). Answer "ok" to keep it, or say what to change.

## A. Decisions

| # | Question | Default today |
|---|---|---|
| 1 | A request that **never reached** the biller (connection refused, 503): payment **Failed** and release the hold, or **Unknown** and retry? | Failed (the biller cannot have processed it) |
| 2 | Retry delays 1 / 5 / 15 minutes: each measured from the **previous attempt**, or all from the moment the payment became Unknown (1, 5, 15 minutes after)? | From the previous attempt (1, then +5, then +15 = 21 minutes in total) |
| 3 | A **TopUpNet** payment waiting for its callback is asked about (same schedule). After the last re-query it is still Pending: what then? Who moves it SentToBiller -> Unknown so reconciliation can handle it? | Not implemented: it stays SentToBiller. Needs a transition from M1 |
| 4 | Reconciliation **day boundary**: UTC day or Cairo day (UTC+2)? | UTC |
| 5 | Reconciliation may **complete** an Unknown payment found in the file (same amount) and **fail** one missing from it. Amount differences are never auto-resolved. OK? | Yes, as described |
| 6 | **Callback security**: TopUpNet's callback has no signature or secret. | **Decided: nothing is added.** The endpoint stays open |
| 7 | **Admin endpoints** (`/api/admin/reconciliation`): roles admin / support once Accounts exists. Until then they are open. OK? | Open |
| 8 | Biller settings (`base_url`, `timeout_seconds`, `protocol`): keep in `appsettings.json` (works for hard case #8) or read from the `billers` table (needs `DbBillerRegistry` and the columns from the ERD)? | Configuration file |
| 9 | **NetCo** (batch CSV, optional): implement it? The brief asks for at least three billers. | Not implemented |
| 10 | ERD: add `reconciliation_items.resolution` (done in `erd.txt`). OK? | Added |

## B. Needed from the rest of the team (the module cannot run end-to-end in the real app without these)

| Port | Owner | What |
|---|---|---|
| `IPaymentOutcomeHandler` | M1 | Atomic, idempotent state change from a late answer (contract in `docs/biller-integration.md` section 2) |
| `IUnknownPaymentStore` | M2 | Reads and writes `payments.query_attempts` / `next_query_at` |
| `IBillerCallbackLog` | M2 | Inserts into `biller_callbacks` |
| `IReconciliationPaymentReader`, `IReconciliationStore` | M2 | Payments of a day; `settlement_files` and `reconciliation_items` |
| Payment Processing | M1 | Call `IBillerGateway`; map outcomes (table in section 1); set `next_query_at` with `RetryPolicy.FirstQueryAt` when a payment becomes Unknown or Pending |
| Program.cs and compose | M1 / M4 | The wiring lines in section 6; `Billers__...` environment variables; the three mock containers (`mocks/README.md`) |
| Event bus | M4 / M1 | Phase 2 asks to evolve Notifications **and Reconciliation** through a broker. Who splits Reconciliation, and which broker (RabbitMQ in compose)? Suggestion: Reconciliation as its own container that publishes "payment completed / failed" events instead of calling `IPaymentOutcomeHandler` in process |

## C. Yours to do (cannot be written for you)

- **Prompt log**: at least 5 new entries including at least 5 AI suggestions you rejected or fixed, with the reason. Write them from your real conversations.
- **Pattern notes**: fill the TODO parts (prompt, answer, critique) in `docs/patterns/`.
- **TDD evidence**: for at least 3 features the commit history must show the failing test first. This bundle is the final state; build the history yourself, e.g. for `RetryPolicy`, duplicate callbacks and reconciliation matching: commit 1 the tests (red), commit 2 the code (green), commit 3 the cleanup.
- **ElectroCo v2 change request**: follow `electroco-v2-change-request/README.md` in your own repo, so the report lists the files from your own `git diff --stat`.
- **Your section of the final report**, the demo and the discussion.

## D. Not verified

- The real xunit run, the mock tests (`WebApplicationFactory`), `docker build` and `docker compose`: not run here. Everything else was compiled and run (see the summary in the chat).
