namespace PayLink.Api.Payments;

/// <summary>
/// Lifecycle states shared by the payment workflow, database status column, and diagrams.
/// </summary>
public enum PaymentState
{
    Initiated,
    FundsHeld,
    SentToBiller,
    Completed,
    Failed,
    Unknown,
    Refunded,
    Rejected
}

/// <summary>
/// A valid change to a payment. Persist each instance as a payment_status_history row.
/// </summary>
public sealed record PaymentStateTransition(
    PaymentState? FromState,
    PaymentState ToState,
    string Reason,
    DateTime OccurredAtUtc);

/// <summary>
/// Central transition policy; invalid changes throw before persistence can mutate a row.
/// </summary>
public static class PaymentStatePolicy
{
    private static readonly IReadOnlyDictionary<PaymentState, PaymentState[]> Allowed =
        new Dictionary<PaymentState, PaymentState[]>
        {
            [PaymentState.Initiated] = [PaymentState.FundsHeld, PaymentState.Rejected],
            [PaymentState.FundsHeld] = [PaymentState.SentToBiller, PaymentState.Failed],
            [PaymentState.SentToBiller] = [PaymentState.Completed, PaymentState.Failed, PaymentState.Unknown],
            [PaymentState.Unknown] = [PaymentState.Completed, PaymentState.Failed],
            [PaymentState.Failed] = [PaymentState.Refunded],
            [PaymentState.Completed] = [],
            [PaymentState.Rejected] = [],
            [PaymentState.Refunded] = []
        };

    public static bool CanTransition(PaymentState from, PaymentState to) =>
        Enum.IsDefined(from) && Enum.IsDefined(to) &&
        Allowed.TryGetValue(from, out var allowedTargets) && allowedTargets.Contains(to);

    public static PaymentStateTransition Create(
        PaymentState from,
        PaymentState to,
        string reason,
        DateTime occurredAtUtc)
    {
        if (!CanTransition(from, to))
        {
            throw new InvalidPaymentTransitionException(from, to);
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("A transition reason is required for the audit trail.", nameof(reason));
        }

        return new PaymentStateTransition(from, to, reason.Trim(), occurredAtUtc);
    }
}

public sealed class InvalidPaymentTransitionException(PaymentState from, PaymentState to)
    : InvalidOperationException($"Payment cannot transition from {from} to {to}.");
