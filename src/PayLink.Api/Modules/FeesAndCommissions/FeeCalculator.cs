using PayLink.Api.Modules.BillerCatalog;
using PayLink.Api.Modules.FeesAndCommissions.Strategies;

namespace PayLink.Api.Modules.FeesAndCommissions;

/// <summary>
/// Strategy context. Picks the strategy for a fee rule (or the promotion strategy when a promotion is active)
/// and rounds the result to 2 decimals. Pure: no database, no clock, so it is trivial to unit test.
/// </summary>
public sealed class FeeCalculator
{
    private readonly Dictionary<string, IFeeStrategy> _strategies;
    private readonly IFeeStrategy _promotion;

    public FeeCalculator(IEnumerable<IFeeStrategy> strategies)
    {
        var all = strategies.ToList();
        _promotion = all.OfType<PromotionFeeStrategy>().Single();
        _strategies = all
            .Where(s => s is not PromotionFeeStrategy)
            .ToDictionary(s => s.CalculationType, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The four built-in strategies, for tests and for code that does not use dependency injection.</summary>
    public static FeeCalculator CreateDefault() => new(DefaultStrategies());

    public static IEnumerable<IFeeStrategy> DefaultStrategies() =>
    [
        new FixedFeeStrategy(),
        new PercentageWithMinFeeStrategy(),
        new TieredFeeStrategy(),
        new PromotionFeeStrategy()
    ];

    public decimal Calculate(FeeRule rule, decimal amount, bool promotionActive)
    {
        if (promotionActive)
            return Round(_promotion.Calculate(rule, amount));

        if (!_strategies.TryGetValue(rule.CalculationType, out var strategy))
            throw new InvalidOperationException($"Unknown fee type '{rule.CalculationType}'.");

        return Round(strategy.Calculate(rule, amount));
    }

    /// <summary>Exact decimal rounding, never floating point (section 2.6).</summary>
    public static decimal Round(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
