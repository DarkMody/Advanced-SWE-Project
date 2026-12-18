namespace PayLink.Api.Modules.Notifications.Eventing;

/// <summary>
/// The broker, as the application sees it. Redis Streams in docker compose, an in-process channel for unit tests
/// and for running without Redis. Messages are delivered at least once, so consumers must be idempotent.
/// </summary>
public interface IEventBus
{
    Task PublishAsync(string stream, string payload, CancellationToken ct);

    /// <summary>
    /// Reads messages for one consumer group until <paramref name="ct"/> is cancelled. A message is acknowledged when
    /// <paramref name="handler"/> returns; if the handler throws, the message is delivered again later.
    /// </summary>
    Task SubscribeAsync(string stream, string group, string consumer, Func<string, CancellationToken, Task> handler, CancellationToken ct);
}

public static class EventStreams
{
    public const string PaymentEvents = "paylink.payment-events";
    public const string NotificationGroup = "notifications";
}
