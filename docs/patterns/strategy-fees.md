# Strategy: fees and promotion (Member 4)

**Folder:** `src/PayLink.Api/Modules/FeesAndCommissions/` (`Strategies/`, `FeeCalculator.cs`, `FeeService.cs`)
**Tests:** `tests/PayLink.Tests/Fees/`

## Problem
Four fee models exist (fixed 2.50, 1.5% with a minimum of 1, tiered 2/4 around 200 EGP, and zero during a promotion), plus the agent commission. The first version kept them in a static dictionary of lambdas inside a static `FeeCalculator`, and `PaymentEndpoints` mixed fee lookup, promotion check and commission arithmetic in two places (inquiry and pay). Adding a fee model meant editing that dictionary; the commission code was in an endpoint and could not be tested without HTTP.

## Code before
`FeeCalculator.Calculate(rule, amount, promotionActive)` with `Strategies` as `Dictionary<string, Func<FeeRule, decimal, decimal>>` and `if (promotionActive) return 0`; `PaymentEndpoints.FeeAsync` and an inline `rate * fee` commission calculation.

## AI refactoring prompt and answer
*(Fill with the prompt you actually used; the draft below describes the work done in the session with Claude.)*
Prompt: role = senior .NET engineer; context = the old `FeeCalculator`, `FeeRule` columns, rules of section 2.6; constraints = values only from configuration, exact decimals, existing endpoints keep working, no new NuGet packages; output = classes plus tests.
Answer: one `IFeeStrategy` per rule, `PromotionFeeStrategy` as a strategy, a `FeeCalculator` context, and an `IFeeService` that reads rule, promotion and commission rate from the store.

## Critique of the answer
- Kept: promotion as its own strategy, so no strategy contains an `if (promotion)`.
- Rejected: a first idea to make `IFeeStrategy` async and let it read the database; the strategies stay pure, so they are trivial to test and cannot hide a query per payment.
- Rejected: an abstract base class with template methods: three one-line strategies do not need it.
- Risk checked: a promotion makes the fee zero, so the agent commission (40% of the fee) is also zero. A test documents it.
- Risk checked: an unknown `CalculationType` throws instead of charging 0.
- Not verified here: compile and test run (the sandbox had no .NET SDK). Run `dotnet test` before merging.

## Final code
`IFeeStrategy` (`Fixed`, `PercentageWithMin`, `Tiered`, `Promotion`), `FeeCalculator` (context, rounding to 2 decimals), `FeeService.QuoteAsync` (fee + commission; promotion by biller and date from the `Promotions` table; rate from `SystemConfigurations.AgentCommissionRate`). `PaymentEndpoints` calls only `IFeeService`. New fee model = new class + one line in `Program.cs`.
