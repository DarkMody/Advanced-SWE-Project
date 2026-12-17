# Member 4: DevOps, Fees and Notifications

## Checklist against the brief

| Brief item | Where |
|---|---|
| Pipeline: build, lint, tests, coverage (70%), images, deploy to main, health check, rollback | `.github/workflows/ci.yml`, `rollback.yml`, `tests/coverage.runsettings`, `scripts/deploy.sh`, `healthcheck.sh`, `rollback.sh` |
| Docker compose with app, DB, mock billers and broker | `docker-compose.yml` (+ `redis`, `notifications-worker`) |
| Fees: Strategy, promotion dates, agent commission, config-driven | `Modules/FeesAndCommissions/`, tests in `tests/PayLink.Tests/Fees/` |
| Notifications: Observer, retry 3 times then undelivered, moved to broker | `Modules/Notifications/`, migration 006, ADR-004 |
| Performance test (100 payments/s for 1 min) | `perf/payments-load.js`, `perf/README.md`, `performance.yml` |
| Hard case #5 | `tests/PayLink.Tests/Notifications/HardCase5Tests.cs` (+ `BrokerDown_PaymentStillCompletes`) |
| Deployment comparison page | `docs/deployment-comparison.md` |
| Pattern notes (Strategy, Observer) | `docs/patterns/strategy-fees.md`, `observer-notifications.md` |
| Prompt log entries | `docs/prompt-log.md` (6 new rows, 5 fixed or rejected) |

## Files changed outside Member 4's own folders (for the review and the report)

- `Payments/PaymentProcessingService.cs`: optional `IPaymentEventPublisher`, publish after a real state change; `PaymentSnapshot` gets `CustomerAccountId`.
- `Payments/PaymentOutcomeHandler.cs`: optional publisher, publish after a late outcome.
- `Payments/PaymentEndpoints.cs`: uses `IFeeService` instead of its own fee and commission code.
- `Persistence/*Store.Payments.cs`: fill `CustomerAccountId` in the snapshot.
- `Program.cs`, `PayLink.Api.csproj` (StackExchange.Redis 2.8.16).
Both new constructor parameters are optional, so existing tests that build these classes by hand still compile.

## Things to do before you merge (not done in the sandbox)

1. **Run `dotnet build` and `dotnet test`.** The sandbox had no .NET SDK and no NuGet access, so nothing was compiled or run. Expect small compile fixes.
2. Run `dotnet format` once (whitespace rules are checked in CI).
3. Check the coverage number in the first CI run; if it is under 70%, look at the report before changing the exclusions in `tests/coverage.runsettings`.
4. `docker compose up --build` and `scripts/smoke-test.sh` on your machine.
5. Register the self-hosted runner with label `paylink-deploy` and set branch protection on `main` (required checks: `build-test`, `docker-stack`).
6. Replace the draft "AI prompt and answer" parts of the two pattern notes with the prompts you really used, and re-write the prompt log rows in your own words.
7. Add real cost figures to `docs/deployment-comparison.md`; run the load test and put the numbers in the final report.
8. TDD evidence: the brief wants the failing test committed before the code for at least 3 features. Suggested: commit `FeeCalculatorTests` first, then the strategies; `NotificationRetryTests.Decide` first, then `NotificationDelivery`; `HardCase5Tests` first, then the publisher hook.

## Decisions to add to the ambiguity list

- A failed payment sends one message (failed and money back), not two as in US-50; the new balance is not included.
- Unknown sends a push only ("still processing, do not pay again").
- Email is not implemented: users have no email address. A new channel is one class + `AddNotificationChannel<T>()`.
- Rejected payments also notify (SMS + push) with the reason.
- Events published while Redis is down are lost (outbox is the next step).
- In-memory mode: support search does not list notifications from `InMemoryNotificationStore` (PostgreSQL mode does).
