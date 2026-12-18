namespace PayLink.Api.Modules.Notifications.Channels;

/// <summary>One way of reaching a customer (SMS, push or email). It only knows how to send one message.</summary>
public interface INotificationChannel
{
    /// <summary>Value stored in Notifications.Channel.</summary>
    string Name { get; }

    Task<DeliveryResult> SendAsync(NotificationMessage message, CancellationToken ct);
}

public interface ISmsProvider
{
    Task<DeliveryResult> SendAsync(string phoneNumber, string body, CancellationToken ct);
}

public interface IPushProvider
{
    Task<DeliveryResult> SendAsync(Guid userId, string body, CancellationToken ct);
}

public interface IEmailProvider
{
    Task<DeliveryResult> SendAsync(string emailAddress, string body, CancellationToken ct);
}
