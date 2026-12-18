namespace PayLink.Api.Modules.Notifications.Channels;

public sealed class EmailChannel(IEmailProvider provider) : INotificationChannel
{
    public string Name => NotificationChannels.Email;

    public Task<DeliveryResult> SendAsync(NotificationMessage message, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(message.EmailAddress)
            ? Task.FromResult(DeliveryResult.Permanent("The customer has no email address."))
            : provider.SendAsync(message.EmailAddress, message.Body, ct);
}
