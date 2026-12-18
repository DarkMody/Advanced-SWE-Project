using PayLink.Api.Modules.Notifications.Eventing;

namespace PayLink.Api.BillerIntegration.Reconciliation;

/// <summary>Asks for a reconciliation through the broker instead of running it in the caller's process.</summary>
public interface IReconciliationRequestPublisher
{
    /// <exception cref="Exception">The broker could not be reached. The caller decides what to tell the user.</exception>
    Task<ReconciliationRequestedEvent> RequestAsync(DateOnly date, string requestedBy, CancellationToken ct);
}

public sealed class BrokerReconciliationRequestPublisher(IEventBus bus, TimeProvider clock) : IReconciliationRequestPublisher
{
    public async Task<ReconciliationRequestedEvent> RequestAsync(DateOnly date, string requestedBy, CancellationToken ct)
    {
        var request = new ReconciliationRequestedEvent(Guid.NewGuid(), date, requestedBy, clock.GetUtcNow());
        await bus.PublishAsync(ReconciliationStreams.Requests, request.Serialize(), ct);
        return request;
    }
}
