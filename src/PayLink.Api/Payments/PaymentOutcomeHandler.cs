using PayLink.Api.BillerIntegration.Contracts;
using PayLink.Api.BillerIntegration.Ports;
using PayLink.Api.Persistence;

namespace PayLink.Api.Payments;

/// <summary>Applies answers that arrive late: callback, re-query or reconciliation.</summary>
public sealed class PaymentOutcomeHandler(IPaymentRecordStore store) : IPaymentOutcomeHandler
{
    public async Task<OutcomeApplication> ApplyAsync(
        string paymentReference, BillerPaymentResult result, OutcomeSource source, CancellationToken ct)
    {
        var payment = await store.FindByReferenceAsync(paymentReference, ct);
        if (payment is null)
            return OutcomeApplication.UnknownReference;

        var (target, reason) = result.Outcome switch
        {
            BillerOutcome.Confirmed => (PaymentState.Completed, $"Confirmed by {source}."),
            BillerOutcome.Refused => (PaymentState.Failed, result.Message ?? $"Refused ({source})."),
            _ => throw new ArgumentException("Only a final result can be applied.", nameof(result))
        };

        var (_, applied) = await store.MoveAsync(payment.Id, target, reason, result.BillerReference, ct);
        return applied ? OutcomeApplication.Applied : OutcomeApplication.AlreadyFinal;
    }
}
