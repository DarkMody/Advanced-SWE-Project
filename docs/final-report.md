# PayLink – Final Project Report

## 1. Project and architecture

PayLink is a .NET bill-payment and digital-wallet backend. Customers fund wallets and submit payments to external billers. The system tracks payment outcomes, fees, commissions and notifications while keeping an auditable ledger.

The application uses a modular monolith. The API contains Accounts and Wallet, Biller Catalog, Payment Processing, Fraud Checks, Biller Integration, Reconciliation, Fees and Commissions, Notifications, Support and Audit. PostgreSQL 16 stores durable business records. An in-memory store supports isolated tests and local development. Redis Streams carries payment events to a separate notification worker. Reconciliation also runs as a worker.

Versioned SQL migrations 001–008 establish the schema and seed data. Wallet balances are calculated from ledger entries. The PostgreSQL store coordinates wallet holds and payment transitions in transactions. Wallet row locks serialize competing holds, and consistent lock ordering reduces deadlock risk.

A payment starts with request validation and an idempotency key. The store checks the request hash and evaluates account, daily-limit and velocity rules. An accepted payment holds funds before calling the biller gateway. Confirmed outcomes capture the hold, refusals release it, and uncertain outcomes retain it until re-query or reconciliation resolves the payment. Repeated requests with the same key and payload return the original payment.

The ADRs in [docs/adr](adr/) explain the modular monolith, atomic payment and idempotency decisions, state and fraud policies, Redis notifications and event-driven reconciliation. Module interfaces keep provider protocols and delivery channels separate from payment coordination. A modular deployment keeps the course stack manageable while allowing workers to run independently.

### Architecture in practice

The main design goal is to keep the business rules understandable as the system grows. The payment module coordinates the lifecycle, while the wallet store owns the ledger operations. This division gives each component a clear responsibility. For example, changing the way an external biller formats a response should primarily affect its adapter. Changing how a hold is recorded belongs in the persistence layer and must preserve the wallet invariants.

A payment has several possible outcomes. When a biller confirms success, the held amount is finalized and any applicable commission is recorded. When the biller refuses, the hold is released. A timeout can leave the actual biller outcome uncertain. The system keeps the hold while scheduled status queries or reconciliation seek a final answer. This is important because an unanswered request may still have been processed by the biller.

The modular monolith also simplifies local development. The API and workers share code and can be built from the same application image, while Compose supplies PostgreSQL and Redis. Workers can run separately so notification delivery and reconciliation do not need to finish before the payment request returns. The trade-off is that modules share a deployment and database, so changes to shared contracts need coordination.

The ledger provides a history of money movement. Available and held balances can be calculated from the corresponding ledger deltas. This makes it possible to explain how a balance changed and compare the result of an operation with its recorded entries. Concurrent requests are especially important when a wallet has enough funds for only one payment. The database transaction and row locks are intended to serialize the balance check and hold creation.

### Example payment scenarios

Consider a customer paying a 350 EGP electricity bill with a 2.50 EGP service fee. The payment requires 352.50 EGP in available funds. When the request is accepted, that amount moves from available to held. The hold reserves the money while the biller processes the request. A confirmed response finalizes the principal and fee. A refusal releases the reserved amount back into the available balance.

If the customer submits the same request again using the same idempotency key, the stored request hash allows the system to recognize the original operation. The existing payment is returned when the payload matches. A different payload with the same key is treated as a conflict. This behavior helps clients recover from an interrupted response without creating another charge.

Agent payments introduce two participants into the same workflow. The customer remains the subject of the payment and the applicable customer limits. The project requirements describe charging the customer and crediting the agent a commission after completion. The team should resolve the open question in the requirements about whether a cash-funded agent model is needed before changing the payer wallet.

A separate scenario occurs when a biller accepts a request but the response is delayed. The payment remains uncertain, and a later callback or scheduled query can provide the result. Reconciliation compares the system records with biller settlement information. A final outcome must be applied consistently even when more than one source reports it.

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

### Why these patterns fit

The Adapter and Factory patterns work together at the biller boundary. Each adapter translates the common payment request into a provider-specific format and translates the reply back into a common outcome. The factory selects the registered adapter for the biller code. This allows the payment workflow to remain independent of XML, JSON and asynchronous callback details.

The fraud chain separates checks into smaller decisions. A check can stop the chain when a rule rejects the request, and later checks can run when the earlier conditions are satisfied. The state machine then constrains the lifecycle of an accepted payment. Keeping allowed transitions explicit helps reviewers reason about which outcomes can move money and which states are final.

The Strategy pattern makes fee calculations easier to test in isolation. Fixed, percentage and tiered rules can be evaluated with known amounts and compared with expected decimal values. The Command pattern packages a re-query as a unit of work, allowing the runner to process due payments individually. The Observer approach separates payment events from channel-specific delivery. These patterns add interfaces and configuration, so tests should also check how the pieces are registered and used together.

### Applying patterns together

The patterns form a sequence during a normal payment. A request enters the payment service, the fraud chain evaluates the applicable rules and the store reserves funds. The gateway uses the factory to select an adapter. The adapter communicates with the biller and returns a common outcome. The state policy determines whether the requested transition is permitted. A state-change event can then be consumed by the notification worker.

This sequence also illustrates the cost of abstraction. An interface makes an individual component easier to substitute in a test, but the application must still register the correct implementation. Integration tests are valuable because they exercise the actual registrations and interactions. For example, a fee strategy can calculate correctly in isolation while a misconfigured fee rule selects a different strategy at runtime.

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
### Interpreting the results

Unit tests check small rules such as fee calculations and allowed state transitions. API integration tests exercise requests through the application and verify the returned results. Database integration tests provide additional evidence about persistence and concurrent operations. A passing in-memory test alone cannot establish how PostgreSQL transactions behave under competing requests.

Line coverage measures how much of the instrumented code executed during the test run. Branch coverage measures the paths taken through conditional decisions. Neither percentage proves that every business scenario is correct. The reported line coverage exceeds the project threshold, while the lower branch coverage suggests that some alternative paths remain untested. Useful follow-up cases include provider timeouts, delayed callbacks and failures during recovery.

The figures above describe the recorded run and its configuration. The historical load result has a separate purpose. It measures behavior under a specified arrival rate and should be repeated when the hosting environment or workload changes. Functional test counts and load-test throughput answer different questions.

### Verification priorities

The most important tests exercise money movement across complete scenarios. A successful payment should leave the expected final balance and no outstanding hold. A refused payment should release the hold. A repeated request should preserve the original payment reference and avoid a second debit. Testing the balance and ledger after each operation provides stronger evidence than checking the HTTP response alone.

Concurrent tests are particularly useful for the case where a wallet can afford only one of several simultaneous payments. The expected result is one accepted hold and the rejection of the remaining requests. Real PostgreSQL tests are needed to verify database locking and transaction behavior. If those tests are skipped in a local environment, the result should be recorded as a verification gap.

The coverage report helps identify areas for further testing. Reviewing uncovered branches can reveal error cases that deserve explicit examples, such as an unavailable biller or an exhausted notification retry. A higher coverage percentage is useful when the added tests assert meaningful business outcomes.

## 4. Delivery pipeline

The [CI workflow](../.github/workflows/ci.yml) runs on pushes and pull requests to main. It restores .NET 10 dependencies, checks formatting, builds Release and runs solution tests. A PostgreSQL service supports integration tests. A separate coverage run collects Cobertura data and fails below 70% domain line coverage. The workflow uploads the coverage report.

The Docker stage builds and starts the Compose stack, runs health and smoke checks and tears it down. Successful pushes to main proceed to the self-hosted deployment job. The deployment script tracks current and previous images and rolls back if the health check fails. Separate workflows support manual rollback and performance testing.

Local Compose is the course demonstration option. The [deployment comparison](deployment-comparison.md) estimates $24/month for a single VM and $92/month for a managed baseline with single-node data services. Its minimum HA data-tier estimate is $182/month. These dated estimates exclude additional components and operating costs. The target environment needs its own load test.

### Pipeline stages and feedback

Formatting checks help keep changes consistent across contributors. The Release build catches compilation problems before the test stage. The test stage evaluates the application and mock billers, with PostgreSQL available for database integration tests. The coverage step provides a measurable threshold for the instrumented domain code and saves the report for later inspection.

The Compose checks exercise the application as a collection of running services. Health checks indicate whether the services have started, and smoke tests exercise a small set of expected interactions. A successful build alone cannot establish that the complete stack starts correctly. The deployment job depends on the earlier job succeeding and is restricted to pushes on the main branch.

A failed deployment health check triggers the rollback process described in the deployment scripts. The team can inspect the workflow logs to identify the failed stage before retrying. Database changes also need consideration when rolling back application images, because the previous application version must be able to work with the current schema.

### Reading a workflow run

A workflow contains jobs, and each job contains ordered steps. The build and test job provides the first feedback on a proposed change. Its logs show whether dependency restoration, formatting, compilation and testing completed. The coverage output supplies the measured line and branch percentages. The uploaded artifact can be used to inspect the underlying report.

The Compose checks provide a second level of feedback. They start the application alongside its supporting services and run health and smoke checks. A failure to download a container image can prevent this stage from starting even when the application tests pass. In that situation, the workflow log helps distinguish an infrastructure download timeout from a failing application test.

Deployment is conditional on a successful earlier job and a push to main. The deployment script checks the running application and retains information about the previous image. The rollback workflow provides a separate manual recovery option. A successful workflow applies to the particular commit and environment shown in the run.

## 5. Lessons from AI

The [prompt log](prompt-log.md) preserves 5 Member 2 entries, 4 Member 1 entries and 6 repository-review entries, Member 2 recorded 1 accepted, 3 fixed and 1 rejected suggestion. The six repository-review entries record six fixes. Member 1 recorded role guidance, implementation, review and documentation steering without a uniform verdict scale. These counts describe logged entries, not all AI interactions.

AI helped organize payment workflows, draft pattern explanations and identify places where tests should check state transitions. The Member 1 prompt explicitly asked the assistant to act as a senior .NET backend engineer and preserve the existing architecture. The adapter and re-query notes also record senior-engineer prompts that specified uncertain outcomes and persisted retry schedules.

AI suggestions needed verification. Member 2 corrected a UTC timestamp mapping, a daily-limit constraint and identifier masking. The OpenAPI package suggestion was rejected over SDK compatibility. The repository review also recorded a fix for the terminal TopUpNet retry state and a correction to deployment cost assumptions. The log distinguishes these fixes from accepted suggestions.

The main lesson is to give AI clear boundaries and verify its claims against tests, source files and measured results. A role prompt can guide the response, while correctness still depends on evidence. For the current verification pass, all four test projects were run separately. The load suite was not rerun.

### What the team learned

The prompt log shows the value of specifying context and expected behavior. Asking for a senior .NET review gave the assistant a role and a defined area of responsibility. Asking it to preserve interfaces and existing work reduced the risk of proposing a broad rewrite. The team could then compare suggestions with the requirements and existing tests.

The recorded corrections demonstrate why generated suggestions need review. A timestamp type can look reasonable in isolation and still fail with the chosen database driver. A fee or limit constraint can look consistent while excluding a valid account configuration. The masking example also showed that a small arithmetic assumption can produce an unexpected output. Each case benefited from checking a concrete example.

For future work, prompts should include the relevant business rule, the boundaries that must remain stable and an observable expected result. The team should record what was suggested, what was accepted or corrected and why. Keeping actual test output separate from historical claims makes the final report easier to verify. The assistant can accelerate explanations and test planning, while the team remains responsible for approving the business behavior.

### Evaluating AI suggestions

A useful review starts with a concrete requirement and an example of the expected behavior. The reviewer can compare the proposed implementation with that example, inspect the relevant tests and decide whether to accept, fix or reject the suggestion. The prompt log records the reason for the decision so other team members can understand it later.

The Member 1 entries cover payment implementation, technical review, architecture review, documentation and scope correction. They demonstrate how the team used role prompts and progressively narrowed the task. The Member 2 entries contain concrete corrections involving timestamps, limits and masking, along with a rejected package recommendation. These records show why a confident explanation still needs validation against the chosen framework and project requirements.

The team can improve future sessions by recording the exact prompt when possible, the affected module, the expected behavior and the observed result. When a prompt is reconstructed, the log should say so. Separating measured results from earlier estimates also makes it easier to discuss the project during the final presentation.

## 6. Conclusion
PayLink combines a transactional payment core with provider adapters, persisted retry schedules and independently processed notifications. The recorded tests and load run support the course objectives. Future work includes repeating the load test on the target host, retaining raw results and evaluating durable event publication.



