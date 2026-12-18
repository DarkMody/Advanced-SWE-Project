using Microsoft.Extensions.Logging;
using PayLink.Api.Payments;

namespace PayLink.Api.Modules.Notifications.Eventing;

/// <summary>
/// Payment Processing's only dependency on notifications: "this payment changed state".
/// It never throws, because a broker problem must not fail or undo a payment (hard case 5).
/// </summary>
public interface IPaymentEventPublisher
{
    Task PublishAsync(PaymentSnapshot payment, string? reason, CancellationToken ct);
}

public sealed class BrokerPaymentEventPublisher(IEventBus bus, TimeProvider clock, ILogger<BrokerPaymentEventPublisher> logger)
    : IPaymentEventPublisher
{
    public async Task PublishAsync(PaymentSnapshot payment, string? reason, CancellationToken ct)
    {
        if (payment.CustomerAccountId is not { } customer)
            return;

        var message = new PaymentStateChangedEvent(
            Guid.NewGuid(), payment.Id, payment.PaymentReference, customer, payment.BillerCode, payment.State,
            payment.PrincipalAmount, payment.FeeAmount, payment.TotalAmount, reason ?? payment.FailureReason,
            clock.GetUtcNow().UtcDateTime);

        try
        {
            await bus.PublishAsync(EventStreams.PaymentEvents, message.Serialize(), ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception,
                "Could not publish the event for payment {Reference} ({State}); the customer will not be notified.",
                payment.PaymentReference, payment.State);
        }
    }
}
