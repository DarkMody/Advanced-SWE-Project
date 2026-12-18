namespace PayLink.Api.Modules.Notifications;

public sealed class InMemoryNotificationStore : INotificationStore
{
    private readonly object _gate = new();
    private readonly Dictionary<Guid, NotificationRecord> _notifications = [];
    private readonly List<NotificationAttemptRecord> _attempts = [];

    public Task<bool> TryCreateAsync(NotificationRecord notification, CancellationToken ct)
    {
        lock (_gate)
        {
            var duplicate = notification.PaymentId is not null && _notifications.Values.Any(n =>
                n.PaymentId == notification.PaymentId && n.EventType == notification.EventType && n.Channel == notification.Channel);
            if (duplicate)
                return Task.FromResult(false);

            _notifications[notification.Id] = notification;
            return Task.FromResult(true);
        }
    }

    public Task<IReadOnlyList<NotificationRecord>> GetDueAsync(DateTime nowUtc, int limit, CancellationToken ct)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<NotificationRecord>>(_notifications.Values
                .Where(n => n.Status == NotificationStatuses.Pending && n.NextRetryAtUtc <= nowUtc)
                .OrderBy(n => n.NextRetryAtUtc)
                .Take(limit)
                .ToList());
        }
    }

    public Task RecordAttemptAsync(NotificationRecord updated, NotificationAttemptRecord attempt, CancellationToken ct)
    {
        lock (_gate)
        {
            _notifications[updated.Id] = updated;
            _attempts.Add(attempt);
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<NotificationRecord>> GetForPaymentAsync(Guid paymentId, CancellationToken ct)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<NotificationRecord>>(_notifications.Values
                .Where(n => n.PaymentId == paymentId).OrderBy(n => n.CreatedAtUtc).ToList());
        }
    }

    public Task<IReadOnlyList<NotificationAttemptRecord>> GetAttemptsAsync(Guid notificationId, CancellationToken ct)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<NotificationAttemptRecord>>(_attempts
                .Where(a => a.NotificationId == notificationId).OrderBy(a => a.AttemptNumber).ToList());
        }
    }
}
