using PayLink.Api.BillerIntegration.Callbacks;
using PayLink.Api.BillerIntegration.Reconciliation;
using PayLink.Api.BillerIntegration.Requery;
using PayLink.Api.Payments;

namespace PayLink.Api.Persistence;

/// <summary>Everything Payment Processing and Biller Integration need from the data layer.</summary>
public interface IPaymentRecordStore : IPayLinkStore, IPaymentWorkflowStore, IUnknownPaymentStore,
    IBillerCallbackLog, IReconciliationPaymentReader, IReconciliationStore
{
    Task<Payments.PaymentSnapshot?> FindByReferenceAsync(string reference, CancellationToken ct);
    Task<bool> HasActivePromotionAsync(Guid billerId, DateTime nowUtc, CancellationToken ct);
}

public sealed class IdempotencyConflictException()
    : InvalidOperationException("This idempotency key was already used with a different request.");

internal static class PaymentRules
{
    public static bool IsFinal(PaymentState state) =>
        state is PaymentState.Completed or PaymentState.Failed or PaymentState.Refunded or PaymentState.Rejected;

    /// <summary>The daily limit resets at Cairo midnight.</summary>
    public static DateTime StartOfCairoDayUtc(DateTime nowUtc)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo");
        var midnight = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, zone).Date;
        if (zone.IsInvalidTime(midnight))
            midnight = midnight.AddHours(1);
        return TimeZoneInfo.ConvertTimeToUtc(midnight, zone);
    }

    public static string NewReference() => "PL-" + Guid.NewGuid().ToString("N")[..20].ToUpperInvariant();
}
