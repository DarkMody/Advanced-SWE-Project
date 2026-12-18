using System.Globalization;
using PayLink.Api.Modules.BillerCatalog;
using PayLink.Api.Persistence;

namespace PayLink.Api.Modules.FeesAndCommissions;

/// <summary>What the customer pays on top of the bill, and what the agent earns for it.</summary>
public sealed record FeeQuote(decimal Fee, decimal AgentCommission, bool PromotionApplied);

public interface IFeeService
{
    /// <summary>Service fee only (bill inquiry, FR-8).</summary>
    Task<FeeQuote> QuoteAsync(BillerServiceItem service, decimal amount, bool paidByAgent, CancellationToken ct);
}

/// <summary>
/// Fees and Commissions module entry point. Every number is read from configuration tables
/// (FeeRules, Promotions, SystemConfigurations), so an admin can change a rule without redeploying (FR-24).
/// </summary>
public sealed class FeeService(IPaymentRecordStore store, FeeCalculator calculator, TimeProvider clock) : IFeeService
{
    public const string AgentCommissionRateKey = "AgentCommissionRate";

    public async Task<FeeQuote> QuoteAsync(BillerServiceItem service, decimal amount, bool paidByAgent, CancellationToken ct)
    {
        var rule = await store.GetActiveFeeRuleAsync(service.Id, ct)
            ?? throw new InvalidOperationException($"No fee rule for service {service.Id}.");

        var promotion = await store.HasActivePromotionAsync(service.BillerId, clock.GetUtcNow().UtcDateTime, ct);
        var fee = calculator.Calculate(rule, amount, promotion);

        var commission = 0m;
        if (paidByAgent)
        {
            var rate = await store.GetSystemConfigAsync(AgentCommissionRateKey, ct)
                ?? throw new InvalidOperationException($"System configuration '{AgentCommissionRateKey}' is missing.");
            commission = CalculateCommission(fee, decimal.Parse(rate.ConfigValue, CultureInfo.InvariantCulture));
        }

        return new FeeQuote(fee, commission, promotion);
    }

    /// <summary>Agent commission: a share of the service fee (40%). No fee (promotion) means no commission.</summary>
    public static decimal CalculateCommission(decimal fee, decimal rate) => FeeCalculator.Round(fee * rate);
}
