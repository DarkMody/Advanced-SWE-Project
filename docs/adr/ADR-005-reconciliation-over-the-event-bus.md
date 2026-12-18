# ADR-005: Reconciliation is event-driven, over the same Redis Streams broker

- **Status:** accepted (Member 3)
- **Date:** 2026-12-17
- **Context in the brief:** section 3.4 / Phase 2 item 4: evolve at least Notifications and Reconciliation through a message broker or event bus (or an equivalent service split), running in docker compose. ADR-004 did this for Notifications and left Reconciliation as the next user of the same bus.

## Problem

Reconciliation was a nightly job inside the API process. Fetching three settlement files, comparing a day of payments and completing or failing Unknown payments is heavy and slow compared with a payment request, and it competed with payments for the same CPU and database connections. `POST /api/admin/reconciliation/run` also held an HTTP request open for the whole run. If the API restarted at 00:30 UTC, that night's reconciliation was lost.

## Options

| Option | For | Against |
|---|---|---|
| A. Keep it in the API process | Nothing new to run | Competes with payments; a restart loses the run; cannot scale or fail independently. Rejected. |
| B. Cron / scheduler container calling the HTTP endpoint | Simple | Still runs inside the API; if the API is down at that moment the run is lost; no retry. Rejected. |
| **C. Request/response events on Redis Streams, with a separate worker container (same image)** | Same broker and pattern as ADR-004 (one thing to learn and run); a request stays in the stream until the worker acknowledges it, so a crash or restart re-delivers it; payments are not slowed down; the worker can be stopped or scaled on its own | At-least-once delivery, so a run must be safe to repeat (it is, see below); one more container |
| D. RabbitMQ or Kafka | Richer routing | A second broker for one nightly message. Rejected for the same reason as in ADR-004. |

## Decision

Option C, with the same three modes as Notifications (`Reconciliation__Mode`):

| Mode | Where | Behaviour |
|---|---|---|
| `Embedded` (default) | local runs, tests, no Redis | Exactly the old behaviour: the nightly job and `POST .../run` run in-process. |
| `Publisher` | `api` container | The nightly job and `POST .../run` only publish a `ReconciliationRequestedEvent` to the stream `paylink.reconciliation-requests` (`POST` answers **202 Accepted** with a request id; **503** if the broker is down). |
| `Consumer` | `reconciliation-worker` container | `ReconciliationWorker` reads the stream in the consumer group `reconciliation`, runs `ReconciliationService.RunAsync(date)`, saves the report, then publishes a `ReconciliationCompletedEvent` (summary only) to `paylink.reconciliation-completed`. |

- The request carries only the day and who asked; no payment data goes through the broker. The report stays in the database and is read with `GET /api/admin/reconciliation?date=`.
- **Idempotency (at-least-once is safe):** a re-run replaces the day's report (`IReconciliationStore.SaveAsync`), and a late answer is applied to a payment only once (`IPaymentOutcomeHandler` returns `AlreadyFinal` the second time and creates no ledger entries). Test: `ReconciliationBrokerTests.Worker_RunningTheSameRequestTwice_...`.
- **Failure handling:** if the run throws, the broker delivers the request again; after 5 failures it goes to `paylink.reconciliation-requests.dead` (same broker code as ADR-004). A biller whose file is missing or unreadable does not throw: it is reported in the report and no payment changes (unchanged from before).
- The nightly timer stays in the API (`ReconciliationBackgroundService`); only the work moved. The worker container sets `BackgroundJobs__Biller=false`, so the re-query and the nightly timer run once, in the API.
- `reconciliation-worker` is the same image as `api` with `Notifications__Mode=Publisher` (which only means "do not run the notification consumer here").

## Who owns which data

Biller Integration still owns the reconciliation tables/reports and the settlement sources. The worker uses the same ports as before (`IReconciliationPaymentReader`, `IReconciliationStore`, `IPaymentOutcomeHandler`), so it changes payment state only through Payment Processing's state machine.

## Consequences

- **Performance:** payment requests no longer share a process with reconciliation; the API does one `XADD` for a request.
- **Availability:** with the worker down, requests wait in the stream and run when it starts; with Redis down, `POST .../run` answers 503 and the nightly request is logged as failed (run it again by hand). A transactional outbox would close that gap, as noted in ADR-004.
- **Modifiability:** a new consumer of "reconciliation completed" (an alert, a dashboard) is one subscriber to `paylink.reconciliation-completed`; Biller Integration does not change.
- **Known limit:** `IEventBus` still lives in `Modules/Notifications/Eventing`; moving it to `Shared/` is a clean-up for later.
- **Operations:** health: `reconciliation-worker` answers `/health` on port 8085; backlog: `XINFO GROUPS paylink.reconciliation-requests`.

## Where in the code

`BillerIntegration/Reconciliation/`: `ReconciliationEvents.cs`, `ReconciliationRequestPublisher.cs`, `ReconciliationWorker.cs`, plus `ReconciliationController` (202 in Publisher mode) and `ReconciliationBackgroundService` (publishes in Publisher mode). Wiring: `AddReconciliationBroker` in `BillerIntegrationModule.cs`, one line in `Program.cs`, and the `reconciliation-worker` service in `docker-compose.yml`. Tests: `tests/PayLink.Tests/BillerIntegration/ReconciliationBrokerTests.cs`.
