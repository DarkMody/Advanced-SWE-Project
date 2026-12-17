namespace PayLink.Api.Payments;

/// <summary>Immutable inputs and configured thresholds used by one payment's fraud checks.</summary>
public sealed record FraudCheckContext(
    Guid CustomerAccountId,
    Guid? AgentAccountId,
    decimal PrincipalAmount,
    decimal DailyPrincipalAlreadyCounted,
    int CustomerAttemptsInWindow,
    int AgentAttemptsForThisCustomerInWindow,
    bool CustomerIsBlocked,
    bool AgentIsBlocked,
    decimal MinimumPayment,
    decimal MaximumPayment,
    decimal CustomerDailyLimit,
    int MaximumAttempts,
    TimeSpan VelocityWindow,
    TimeSpan BlockDuration);

public sealed record FraudDecision(bool IsAllowed, string? RejectionReason = null, bool BlockCustomer = false, bool BlockAgent = false)
{
    public static FraudDecision Allow() => new(true);

    public static FraudDecision Reject(string reason, bool blockCustomer = false, bool blockAgent = false) =>
        new(false, reason, blockCustomer, blockAgent);
}

/// <summary>
/// A Chain of Responsibility entry. Each rule either passes control to the next rule
/// or returns a business rejection; infrastructure can persist that rejection and audit.
/// </summary>
public abstract class FraudCheck
{
    private FraudCheck? _next;

    public FraudCheck SetNext(FraudCheck next)
    {
        _next = next;
        return next;
    }

    public FraudDecision Evaluate(FraudCheckContext context)
    {
        var decision = Check(context);
        return decision.IsAllowed ? _next?.Evaluate(context) ?? FraudDecision.Allow() : decision;
    }

    protected abstract FraudDecision Check(FraudCheckContext context);
}

/// <summary>Rejects blocked actors and amounts outside the configured single-payment range.</summary>
public sealed class AccountAndAmountCheck : FraudCheck
{
    protected override FraudDecision Check(FraudCheckContext context)
    {
        if (context.CustomerIsBlocked)
            return FraudDecision.Reject("Customer account is blocked.");
        if (context.AgentAccountId is not null && context.AgentIsBlocked)
            return FraudDecision.Reject("Agent account is blocked for customer payments.");
        if (context.PrincipalAmount < context.MinimumPayment || context.PrincipalAmount > context.MaximumPayment)
            return FraudDecision.Reject($"Payment amount must be between {context.MinimumPayment:0.00} and {context.MaximumPayment:0.00} EGP.");

        return FraudDecision.Allow();
    }
}

/// <summary>Counts principal only, including held/unknown/completed payments as required by US-37.</summary>
public sealed class DailyLimitCheck : FraudCheck
{
    protected override FraudDecision Check(FraudCheckContext context) =>
        context.DailyPrincipalAlreadyCounted + context.PrincipalAmount > context.CustomerDailyLimit
            ? FraudDecision.Reject($"Daily payment limit is {context.CustomerDailyLimit:0.00} EGP; remaining today: {Math.Max(0, context.CustomerDailyLimit - context.DailyPrincipalAlreadyCounted):0.00} EGP.")
            : FraudDecision.Allow();
}

/// <summary>
/// Applies the sliding-window velocity rule. A duplicate idempotency key never reaches
/// this check; the persistence boundary must claim the key before recording an attempt.
/// </summary>
public sealed class VelocityCheck : FraudCheck
{
    protected override FraudDecision Check(FraudCheckContext context)
    {
        var breached = context.CustomerAttemptsInWindow >= context.MaximumAttempts ||
            (context.AgentAccountId is not null && context.AgentAttemptsForThisCustomerInWindow >= context.MaximumAttempts);

        return breached
            ? FraudDecision.Reject(
                $"Too many payment attempts. Try again after {context.BlockDuration.TotalMinutes:0} minutes.",
                blockCustomer: true,
                blockAgent: context.AgentAccountId is not null && context.AgentAttemptsForThisCustomerInWindow >= context.MaximumAttempts)
            : FraudDecision.Allow();
    }
}

/// <summary>Builds the standard Member 1 rule order: account/amount, daily limit, velocity.</summary>
public static class PayLinkFraudChecks
{
    public static FraudCheck CreateDefaultChain()
    {
        var first = new AccountAndAmountCheck();
        first.SetNext(new DailyLimitCheck()).SetNext(new VelocityCheck());
        return first;
    }
}
