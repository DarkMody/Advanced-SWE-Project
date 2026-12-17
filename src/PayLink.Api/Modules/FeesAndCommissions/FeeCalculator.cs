using PayLink.Api.Modules.BillerCatalog;

namespace PayLink.Api.Modules.FeesAndCommissions;

/// <summary>Strategy: one way of computing a fee per FeeRule.CalculationType.</summary>
public static class FeeCalculator
{
    private static readonly Dictionary<string, Func<FeeRule, decimal, decimal>> Strategies =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Fixed"] = (rule, _) => rule.FixedAmount ?? 0,
            ["PercentageWithMin"] = (rule, amount) => Math.Max(amount * (rule.PercentageRate ?? 0), rule.MinFeeAmount ?? 0),
            ["Tiered"] = (rule, amount) => amount <= (rule.TierThreshold ?? 0) ? rule.TierLowFee ?? 0 : rule.TierHighFee ?? 0
        };

    public static decimal Calculate(FeeRule rule, decimal amount, bool promotionActive) =>
        promotionActive ? 0 : Round(Strategies.TryGetValue(rule.CalculationType, out var strategy)
            ? strategy(rule, amount)
            : throw new InvalidOperationException($"Unknown fee type '{rule.CalculationType}'."));

    public static decimal Round(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
