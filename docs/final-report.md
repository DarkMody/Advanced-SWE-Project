# PayLink – Final Project Report

## 1. Project and architecture

PayLink is a .NET bill-payment and digital-wallet backend. Customers fund wallets and submit payments to external billers. The system tracks payment outcomes, fees, commissions and notifications while keeping an auditable ledger.

The application uses a modular monolith. The API contains Accounts and Wallet, Biller Catalog, Payment Processing, Fraud Checks, Biller Integration, Reconciliation, Fees and Commissions, Notifications, Support and Audit. PostgreSQL 16 stores durable business records. An in-memory store supports isolated tests and local development. Redis Streams carries payment events to a separate notification worker. Reconciliation also runs as a worker.

Versioned SQL migrations 001–008 establish the schema and seed data. Wallet balances are calculated from ledger entries. The PostgreSQL store coordinates wallet holds and payment transitions in transactions. Wallet row locks serialize competing holds, and consistent lock ordering reduces deadlock risk.

A payment starts with request validation and an idempotency key. The store checks the request hash and evaluates account, daily-limit and velocity rules. An accepted payment holds funds before calling the biller gateway. Confirmed outcomes capture the hold, refusals release it, and uncertain outcomes retain it until re-query or reconciliation resolves the payment. Repeated requests with the same key and payload return the original payment.

The ADRs in [docs/adr](adr/) explain the modular monolith, atomic payment and idempotency decisions, state and fraud policies, Redis notifications and event-driven reconciliation. Module interfaces keep provider protocols and delivery channels separate from payment coordination. A modular deployment keeps the course stack manageable while allowing workers to run independently.

## 2. Pattern catalogue

| Pattern | Implementation and purpose | Trade-off |
|---|---|---|
| State machine | `Payments/PaymentState.cs` and store transitions define allowed payment states. | The enum and transition table implement a state machine. There are no separate GoF State objects. |
| Chain of Responsibility | `Payments/FraudChecks.cs` evaluates account, amount, daily limit and velocity checks. | Check ordering matters and counters must be supplied consistently by persistence. |
| Adapter | ElectroCo REST/JSON, AquaCo XML and TopUpNet asynchronous JSON use `IBillerAdapter`. | Provider-specific changes remain in adapters and configuration. |
| Factory | `BillerAdapterFactory` selects registered adapters by biller code. | New billers need registration and configuration. |
| Command | Re-query commands run through a factory and runner with persisted attempt timing. | Non-final responses must preserve holds and move to reconciliation when retries end. |
| Strategy | Fee strategies cover fixed, percentage with minimum, tiered and promotional rules. | Configuration must select the intended strategy. |
| Observer | Payment events drive SMS, push and optional email channels. Redis Streams separates publication and consumption. | Delivery retries and worker recovery need independent testing. Events can be lost if publication fails before durable storage. |
| Repository / Store | PostgreSQL and in-memory implementations share store contracts. | In-memory tests cannot establish PostgreSQL transaction behavior. |

See [pattern notes](patterns/README.md) and [payment pattern analysis](patterns/chain-of-responsibility-and-state.md) for implementation details.

## 3. Testing and coverage

The following results were measured on 18 December 2026 using .NET 10, Release configuration, in a temporary copy of the repository.

| Test project | Passed | Failed | Skipped | Total |
|---|---:|---:|---:|---:|
| PayLink.Tests | 271 | 0 | 0 | 271 |
| AquaCo.Mock.Tests | 46 | 0 | 0 | 46 |
| ElectroCo.Mock.Tests | 45 | 0 | 0 | 45 |
| TopUpNet.Mock.Tests | 30 | 0 | 0 | 30 |
| **Total** | **392** | **0** | **0** | **392** |


The PayLink coverage run reported **3,302/3,773 lines (87.51%)** and **68.65% branch coverage**, exceeding the 70% line threshold. Coverage uses `tests/coverage.runsettings`. The command was `dotnet test tests/PayLink.Tests/PayLink.Tests.csproj -c Release -p:NuGetAudit=false --settings tests/coverage.runsettings --collect:"XPlat Code Coverage"` with results directed to the temporary copy.

The functional suites cover the eight hard cases below. PostgreSQL-specific behavior requires a configured database run.

| Hard case | Expected behavior |
|---|---|
| 1. Duplicate request | Replay the existing payment or reject a conflicting payload. |
| 2. ElectroCo timeout | Preserve the hold while the outcome is uncertain. |
| 3. AquaCo refusal | Release the hold and process notifications independently. |
| 4. Concurrent holds | Allow only the affordable hold and prevent negative balances. |
| 5. SMS outage | Retry delivery and mark it Undelivered after three attempts. |
| 6. Duplicate TopUpNet callback | Avoid repeated money movement. |
| 7. Settlement mismatch | Record the discrepancy for reconciliation review. |
| 8. New biller | Register an adapter without changing core payment logic. |

The earlier draft recorded 6,000 completed payments at 100 arrivals/s, p50 256 ms, p95 304 ms and maximum 568 ms, with zero dropped iterations, errors, negative balances, double charges or stuck holds across 1,500 wallets. The overall rate including setup and teardown was 87.3/s. This load test was not rerun in this session; the figures remain historical and require the original k6 summary for independent verification.
## 4. Delivery pipeline

The [CI workflow](../.github/workflows/ci.yml) runs on pushes and pull requests to main. It restores .NET 10 dependencies, checks formatting, builds Release and runs solution tests. A PostgreSQL service supports integration tests. A separate coverage run collects Cobertura data and fails below 70% domain line coverage. The workflow uploads the coverage report.

The Docker stage builds and starts the Compose stack, runs health and smoke checks and tears it down. Successful pushes to main proceed to the self-hosted deployment job. The deployment script tracks current and previous images and rolls back if the health check fails. Separate workflows support manual rollback and performance testing.

Local Compose is the course demonstration option. The [deployment comparison](deployment-comparison.md) estimates $24/month for a single VM and $92/month for a managed baseline with single-node data services. Its minimum HA data-tier estimate is $182/month. These dated estimates exclude additional components and operating costs. The target environment needs its own load test.

## 5. Lessons from AI

The [prompt log](prompt-log.md) preserves 5 Member 2 entries, 4 Member 1 entries and 6 repository-review entries, plus this session's documentation request. Member 2 recorded 1 accepted, 3 fixed and 1 rejected suggestion. The six repository-review entries record six fixes. Member 1 recorded role guidance, implementation, review and documentation steering without a uniform verdict scale. These counts describe logged entries, not all AI interactions.

AI helped organize payment workflows, draft pattern explanations and identify places where tests should check state transitions. The Member 1 prompt explicitly asked the assistant to act as a senior .NET backend engineer and preserve the existing architecture. The adapter and re-query notes also record senior-engineer prompts that specified uncertain outcomes and persisted retry schedules.

AI suggestions needed verification. Member 2 corrected a UTC timestamp mapping, a daily-limit constraint and identifier masking. The OpenAPI package suggestion was rejected over SDK compatibility. The repository review also recorded a fix for the terminal TopUpNet retry state and a correction to deployment cost assumptions. The log distinguishes these fixes from accepted suggestions.

The main lesson is to give AI clear boundaries and verify its claims against tests, source files and measured results. A role prompt can guide the response, while correctness still depends on evidence. For the current verification pass, all four test projects were run separately. The load suite was not rerun.

## 6. Conclusion
PayLink combines a transactional payment core with provider adapters, persisted retry schedules and independently processed notifications. The recorded tests and load run support the course objectives. Future work includes repeating the load test on the target host, retaining raw results and evaluating durable event publication.

