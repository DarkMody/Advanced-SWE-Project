namespace PayLink.Api.Modules.Notifications.Channels;

public sealed class SmsChannel(ISmsProvider provider) : INotificationChannel
{
    public string Name => NotificationChannels.Sms;

    public Task<DeliveryResult> SendAsync(NotificationMessage message, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(message.PhoneNumber)
            ? Task.FromResult(DeliveryResult.Permanent("The customer has no phone number."))
            : provider.SendAsync(message.PhoneNumber, message.Body, ct);
}
