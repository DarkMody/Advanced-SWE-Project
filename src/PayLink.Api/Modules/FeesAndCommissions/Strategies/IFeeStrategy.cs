using PayLink.Api.Modules.BillerCatalog;

namespace PayLink.Api.Modules.FeesAndCommissions.Strategies;

/// <summary>
/// Strategy pattern: one way of computing a service fee. The strategy is chosen by
/// <see cref="FeeRule.CalculationType"/>, so a new fee model is a new class, not a new "if" in the payment flow.
/// All values come from the <see cref="FeeRule"/> row (configuration), never from constants in code.
/// </summary>
public interface IFeeStrategy
{
    /// <summary>The value stored in FeeRules.CalculationType that selects this strategy.</summary>
    string CalculationType { get; }

    decimal Calculate(FeeRule rule, decimal amount);
}

/// <summary>Electricity and water: a fixed amount (2.50 EGP).</summary>
public sealed class FixedFeeStrategy : IFeeStrategy
{
    public string CalculationType => "Fixed";

    public decimal Calculate(FeeRule rule, decimal amount) => rule.FixedAmount ?? 0m;
}

/// <summary>Mobile top-up: a percentage of the amount with a minimum (1.5%, minimum 1 EGP).</summary>
public sealed class PercentageWithMinFeeStrategy : IFeeStrategy
{
    public string CalculationType => "PercentageWithMin";

    public decimal Calculate(FeeRule rule, decimal amount) =>
        Math.Max(amount * (rule.PercentageRate ?? 0m), rule.MinFeeAmount ?? 0m);
}

/// <summary>Internet: a low fee up to a threshold and a high fee above it (2 EGP up to 200, 4 EGP above).</summary>
public sealed class TieredFeeStrategy : IFeeStrategy
{
    public string CalculationType => "Tiered";

    public decimal Calculate(FeeRule rule, decimal amount) =>
        amount <= (rule.TierThreshold ?? 0m) ? rule.TierLowFee ?? 0m : rule.TierHighFee ?? 0m;
}
