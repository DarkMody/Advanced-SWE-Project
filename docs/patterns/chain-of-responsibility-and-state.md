# Member 1 pattern review: fraud chain and payment state machine

## Chain of Responsibility review

### What the implementation does

`PayLinkFraudChecks.CreateDefaultChain()` links three checks in this order:

1. `AccountAndAmountCheck` rejects blocked accounts and out-of-range principal amounts.
2. `DailyLimitCheck` rejects when today's counted principal plus this principal exceeds the account's configured limit.
3. `VelocityCheck` rejects when the configured number of eligible attempts has already been reached, and returns flags for the store to persist temporary blocks.

Each handler returns `FraudDecision.Allow()` to continue or a rejection to stop the chain. `PostgresPayLinkStore.TryBeginAsync` and `InMemoryPayLinkStore.TryBeginAsync` create the context from current store values. Both exclude same-key duplicate submissions before recording/counting a new attempt and filter attempt timestamps using `VelocityWindow`.

### Why the pattern fits

The checks are separate business rules with a meaningful order and a short-circuit result. A new check can be added without turning the existing checks into one large conditional. This is a real Chain of Responsibility implementation because handlers hold a reference to the next handler and forward only when they allow.

### Issues and limitations

- `SetNext` is public and mutates a chain node. It accepts null at runtime and does not detect self-links or cycles. A cycle would recurse indefinitely in `Evaluate`. The current default builder constructs a fixed, acyclic chain once at startup, so this is a misuse hazard rather than an active failure path.
- `Evaluate` assumes non-null context and valid configuration/count values. Persistence currently supplies them from the database; invalid admin configuration must continue to be rejected before it reaches this method.
- Rule order affects the rejection shown to the caller. Keep the order explicit and cover it with tests when a rule is added.
- `VelocityCheck` evaluates already-counted attempts; it does not query or calculate its own time window. The two stores do that work using the configured window. Moving the count out of the stores would change ownership and is not part of this design.

## State implementation review

### What the implementation does

`PaymentState` is the persisted lifecycle vocabulary. `PaymentStatePolicy` contains the allowed transition table, rejects undefined enum values through `CanTransition`, and creates transition records only for allowed edges. Both persistence stores call the policy while holding their payment-operation lock/row lock. PostgreSQL performs money movement, status-history insertion, update of `Payments`, and audit insertion in one transaction. The in-memory implementation serializes the operation and mirrors those effects.

Callbacks, re-query replies, and reconciliation outcomes converge through `PaymentOutcomeHandler` and the same store `MoveAsync` operation. If a payment is already final, the store reports `Applied = false`, so a repeated answer does not move money again.

### State machine versus GoF State Pattern

This implementation is a **finite state machine**: an enum names the states and a transition table determines valid edges. It is **not the GoF State Pattern** because there are no per-state objects that receive operations and vary behavior polymorphically. Calling it “State Pattern” in a pattern inventory is imprecise; “payment state machine” describes the code accurately.

The table is appropriate for eight fixed persisted statuses. A GoF State Pattern would make sense if each state's behavior became large enough to warrant separate objects. It would require mapping those objects back to persisted status values and would add indirection without helping the current transition rules.

### Issues and limitations

- The rule table protects application paths, not direct SQL edits. `Payments.State` is text without a database check constraint enumerating valid values; a corrupt/unknown stored value causes `Enum.Parse<PaymentState>` to fail when loaded.
- `PaymentRules.IsFinal` treats `Failed` as final for movement calls, while `MoveAsync(Failed)` immediately records the intermediate `Failed → Refunded` history and persists `Refunded`. This is safe while both operations remain atomic in `MoveAsync`; callers should not introduce a separate persisted `Failed` state without reviewing that behavior.
- `PaymentStatePolicy.Create` checks the edge and a non-empty reason, but does not enforce UTC on its supplied timestamp. The actual stores use UTC timestamps; if the factory becomes the persistence path, add an explicit UTC invariant.
- `Failed → Refunded` currently means “release the still-held amount.” It is not a refund of captured money. The persisted lifecycle names are shared with the ERD and diagram, so this review documents the meaning rather than renaming states.

## Comparison summary

| Concern | Selected implementation | Alternative and why it was not selected |
|---|---|---|
| Fraud rules | Ordered Chain of Responsibility | One combined validator is shorter at first but harder to extend/review; a rules collection needs explicit aggregation and can evaluate checks that should short-circuit. |
| Payment lifecycle | Enum and transition-table state machine | GoF State objects add classes and persistence mapping for a small fixed lifecycle; direct status assignment scatters and weakens transition validation. |


## Structured implementation note (Member 1)

### Problem and code before

Fraud conditions were easy to grow into a single validation method with nested conditions and order-dependent return statements. Payment transitions were also at risk of being scattered as direct status assignments across callbacks, timeout handling, payment processing and reconciliation.

### AI prompt and answer

**Prompt:**

> Act as a backend architect reviewing PayLink's payment domain. Use Chain of Responsibility for the independent fraud rules (blocked account, amount/daily limit, velocity) with explicit short-circuit behavior. For payment lifecycle, model the exact allowed transitions from the project brief, reject every other transition, and ensure stores persist state changes, ledger changes, transition history and audit data atomically. Do not claim the GoF State pattern unless separate polymorphic state objects actually exist. Include tests for rule ordering, invalid transitions, duplicate outcomes and race conditions.

**Answer applied:**

`PayLinkFraudChecks.CreateDefaultChain()` composes independent handlers. `PaymentStatePolicy` defines the persisted lifecycle transition table and both stores enforce it under their operation lock/transaction. Callback, re-query and reconciliation outcomes converge on `PaymentOutcomeHandler` and the same store transition operation.

### Critique and final code

- **Kept:** the ordered handlers make short-circuit behavior explicit and independently testable; the transition table centralizes the allowed lifecycle edges.
- **Rejected:** treating a mutable enum plus transition table as the GoF State pattern. This is a finite state machine, not a polymorphic state-object implementation, and must not be counted as a separate GoF pattern in the rubric.
- **Risk recorded:** the fraud chain builder must remain acyclic, and direct SQL writes can bypass application transition validation unless database constraints are added.
- **Final code:** `src/PayLink.Api/Payments/FraudChecks.cs`, `PaymentState.cs`, `PaymentStatePolicy.cs`, the `MoveAsync` implementations in `src/PayLink.Api/Persistence/`, and the related fraud/payment tests.
