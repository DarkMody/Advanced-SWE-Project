namespace PayLink.Api.Modules.Notifications;

/// <summary>Persistence port of the Notifications module. Postgres in production, in memory for tests and local runs.</summary>
public interface INotificationStore
{
    /// <summary>
    /// Saves the notification unless one already exists for the same payment, event type and channel.
    /// Returns false for the duplicate, which is how a repeated broker message or a duplicate callback sends nothing twice.
    /// </summary>
    Task<bool> TryCreateAsync(NotificationRecord notification, CancellationToken ct);

    /// <summary>Pending notifications whose next retry time has come.</summary>
    Task<IReadOnlyList<NotificationRecord>> GetDueAsync(DateTime nowUtc, int limit, CancellationToken ct);

    /// <summary>Saves the new status of a notification and the attempt that caused it, together.</summary>
    Task RecordAttemptAsync(NotificationRecord updated, NotificationAttemptRecord attempt, CancellationToken ct);

    Task<IReadOnlyList<NotificationRecord>> GetForPaymentAsync(Guid paymentId, CancellationToken ct);

    Task<IReadOnlyList<NotificationAttemptRecord>> GetAttemptsAsync(Guid notificationId, CancellationToken ct);
}
