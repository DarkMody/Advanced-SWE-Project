using PayLink.Api.Modules.BillerCatalog;

namespace PayLink.Api.Modules.FeesAndCommissions.Strategies;

/// <summary>
/// Promotion: the fee is zero while a promotion is active for the biller. It is a strategy of its own
/// (not an "if promotion" inside every other strategy), and the dates come from the Promotions table.
/// </summary>
public sealed class PromotionFeeStrategy : IFeeStrategy
{
    public string CalculationType => "Promotion";

    public decimal Calculate(FeeRule rule, decimal amount) => 0m;
}
