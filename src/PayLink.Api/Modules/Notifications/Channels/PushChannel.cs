namespace PayLink.Api.Modules.Notifications.Channels;

public sealed class PushChannel(IPushProvider provider) : INotificationChannel
{
    public string Name => NotificationChannels.Push;

    public Task<DeliveryResult> SendAsync(NotificationMessage message, CancellationToken ct) =>
        provider.SendAsync(message.UserId, message.Body, ct);
}
