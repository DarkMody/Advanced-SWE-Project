namespace PayLink.Api.Modules.Notifications;

/// <summary>Channel names as stored in Notifications.Channel.</summary>
public static class NotificationChannels
{
    public const string Sms = "SMS";
    public const string Push = "Push";
    public const string Email = "Email";
}

/// <summary>Status values as stored in Notifications.Status (US-52).</summary>
public static class NotificationStatuses
{
    public const string Pending = "Pending";
    public const string Sent = "Sent";
    public const string Undelivered = "Undelivered";
}

/// <summary>Event types as stored in Notifications.EventType.</summary>
public static class NotificationEventTypes
{
    public const string PaymentCompleted = "PaymentCompleted";
    public const string PaymentFailed = "PaymentFailed";
    public const string PaymentRejected = "PaymentRejected";
    public const string PaymentProcessing = "PaymentProcessing";
}

/// <summary>One message to one person on one channel (a row of the Notifications table).</summary>
public sealed record NotificationRecord
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public Guid? PaymentId { get; init; }
    public required string Channel { get; init; }
    public required string EventType { get; init; }
    public required string RenderedBody { get; init; }
    public required string Status { get; init; }
    public int AttemptCount { get; init; }
    public DateTime? NextRetryAtUtc { get; init; }
    public DateTime CreatedAtUtc { get; init; }
}

/// <summary>One try to deliver a notification (a row of NotificationAttempts), so support can see what happened.</summary>
public sealed record NotificationAttemptRecord(
    Guid Id,
    Guid NotificationId,
    int AttemptNumber,
    bool IsSuccess,
    bool IsPermanentError,
    string? ErrorMessage,
    DateTime AttemptedAtUtc);

/// <summary>What a channel has to send. The phone number is looked up at send time and is never put on the broker.</summary>
public sealed record NotificationMessage(Guid NotificationId, Guid UserId, string? PhoneNumber, string Body, string? EmailAddress = null);

/// <summary>
/// Result of one delivery attempt. A temporary error (timeout, provider down) is retried;
/// a permanent error (for example an invalid phone number) makes the notification Undelivered at once.
/// </summary>
public sealed record DeliveryResult(bool IsSuccess, bool IsPermanentError = false, string? Error = null)
{
    public static DeliveryResult Ok { get; } = new(true);

    public static DeliveryResult Temporary(string error) => new(false, false, error);

    public static DeliveryResult Permanent(string error) => new(false, true, error);
}
