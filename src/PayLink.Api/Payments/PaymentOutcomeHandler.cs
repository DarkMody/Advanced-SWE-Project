using PayLink.Api.BillerIntegration.Contracts;
using PayLink.Api.BillerIntegration.Ports;
using PayLink.Api.Modules.Notifications.Eventing;
using PayLink.Api.Persistence;

namespace PayLink.Api.Payments;

/// <summary>Applies answers that arrive late: callback, re-query or reconciliation.</summary>
public sealed class PaymentOutcomeHandler(IPaymentRecordStore store, IPaymentEventPublisher? events = null) : IPaymentOutcomeHandler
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

        var (moved, applied) = await store.MoveAsync(payment.Id, target, reason, result.BillerReference, ct);
        if (!applied)
            return OutcomeApplication.AlreadyFinal;

        // A late answer is the moment the customer learns the result (callback, re-query, reconciliation).
        if (events is not null)
        {
            try
            {
                await events.PublishAsync(moved, reason, ct);
            }
            catch (Exception)
            {
                // The outcome is already saved; a lost notification must not turn it into an error.
            }
        }

        return OutcomeApplication.Applied;
    }
}
