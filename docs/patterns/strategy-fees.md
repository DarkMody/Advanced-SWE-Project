# Strategy: fees and promotion (Member 4)

**Folder:** `src/PayLink.Api/Modules/FeesAndCommissions/` (`Strategies/`, `FeeCalculator.cs`, `FeeService.cs`)
**Tests:** `tests/PayLink.Tests/Fees/`

## Problem
Four fee models exist (fixed 2.50, 1.5% with a minimum of 1, tiered 2/4 around 200 EGP, and zero during a promotion), plus the agent commission. The first version kept them in a static dictionary of lambdas inside a static `FeeCalculator`, and `PaymentEndpoints` mixed fee lookup, promotion check and commission arithmetic in two places (inquiry and pay). Adding a fee model meant editing that dictionary; the commission code was in an endpoint and could not be tested without HTTP.

## Code before
`FeeCalculator.Calculate(rule, amount, promotionActive)` with `Strategies` as `Dictionary<string, Func<FeeRule, decimal, decimal>>` and `if (promotionActive) return 0`; `PaymentEndpoints.FeeAsync` and an inline `rate * fee` commission calculation.

## AI refactoring prompt and answer
**Prompt:**
> Act as a senior .NET engineer. Refactor `src/PayLink.Api/Modules/FeesAndCommissions/` and remove the inline fee/commission logic from `PaymentEndpoints`.
> Context: `FeeRule` has `CalculationType`, `FixedAmount`, `PercentageRate`, `MinAmount`, `ThresholdAmount`, `LowTierAmount`, `HighTierAmount`. Section 2.6 requires 4 models: Fixed (2.50), PercentageWithMin (1.5%, min 1.00), Tiered (2.00 <= 200 EGP < 4.00), and Promotion (0 fee within active `Promotions` date window), plus Agent Commission (`SystemConfigurations.AgentCommissionRate`, e.g., 40% of fee).
> Constraints: all numbers must be config/DB-driven (no hardcoded constants), use exact `decimal` arithmetic rounded to 2 decimal places, keep existing `/api/v1/fees` and `/api/v1/payments` contracts working, no new NuGet packages, and provide xUnit tests.

**Answer:**
Created `IFeeStrategy` with four pure implementations (`FixedFeeStrategy`, `PercentageWithMinFeeStrategy`, `TieredFeeStrategy`, `PromotionFeeStrategy`), a `FeeCalculator` context that selects the strategy and rounds to 2 decimals, and `IFeeService` / `FeeService.QuoteAsync` to load the active `FeeRule`, `Promotions` window, and `AgentCommissionRate` from `IPayLinkStore`. `PaymentEndpoints` now delegates all quoting to `IFeeService`.

## Critique of the answer
- Kept: promotion as its own strategy, so no strategy contains an `if (promotion)`.
- Rejected: a first idea to make `IFeeStrategy` async and let it read the database; the strategies stay pure, so they are trivial to test and cannot hide a query per payment.
- Rejected: an abstract base class with template methods: three one-line strategies do not need it.
- Risk checked: a promotion makes the fee zero, so the agent commission (40% of the fee) is also zero. A test documents it.
- Risk checked: an unknown `CalculationType` throws instead of charging 0.
- Not verified here: compile and test run (the sandbox had no .NET SDK). Run `dotnet test` before merging.

## Final code
`IFeeStrategy` (`Fixed`, `PercentageWithMin`, `Tiered`, `Promotion`), `FeeCalculator` (context, rounding to 2 decimals), `FeeService.QuoteAsync` (fee + commission; promotion by biller and date from the `Promotions` table; rate from `SystemConfigurations.AgentCommissionRate`). `PaymentEndpoints` calls only `IFeeService`. New fee model = new class + one line in `Program.cs`.
