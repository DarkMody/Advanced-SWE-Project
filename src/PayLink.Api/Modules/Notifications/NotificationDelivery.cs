using Microsoft.Extensions.Logging;
using PayLink.Api.Modules.Notifications.Channels;
using PayLink.Api.Persistence;

namespace PayLink.Api.Modules.Notifications;

/// <summary>
/// Sends one notification and decides what happens next: Sent, retry later, or Undelivered.
/// Rule (FR-23, US-52): one first attempt plus up to 3 retries (4 attempts in total) for temporary errors;
/// a permanent error is Undelivered at once. There is no fallback to another channel.
/// </summary>
public sealed class NotificationDelivery(
    IEnumerable<INotificationChannel> channels,
    INotificationStore store,
    IPayLinkStore accounts,
    NotificationSettings settings,
    TimeProvider clock,
    ILogger<NotificationDelivery> logger)
{
    private readonly Dictionary<string, INotificationChannel> _channels =
        channels.ToDictionary(c => c.Name, StringComparer.OrdinalIgnoreCase);

    public async Task<NotificationRecord> AttemptAsync(NotificationRecord notification, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var attemptNumber = notification.AttemptCount + 1;

        DeliveryResult result;
        if (!_channels.TryGetValue(notification.Channel, out var channel))
        {
            result = DeliveryResult.Permanent($"No channel named '{notification.Channel}' is configured.");
        }
        else
        {
            try
            {
                var user = await accounts.GetUserByIdAsync(notification.UserId, ct);
                var message = new NotificationMessage(notification.Id, notification.UserId, user?.PhoneNumber, notification.RenderedBody, user?.EmailAddress);
                result = await channel.SendAsync(message, ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                result = DeliveryResult.Temporary(exception.Message);
            }
        }

        var retry = await settings.GetAsync(ct);
        var updated = Decide(notification, result, attemptNumber, retry, now);

        await store.RecordAttemptAsync(updated,
            new NotificationAttemptRecord(Guid.NewGuid(), notification.Id, attemptNumber, result.IsSuccess,
                result.IsPermanentError, result.Error, now), ct);

        if (updated.Status == NotificationStatuses.Undelivered)
        {
            logger.LogWarning("Notification {Id} ({Channel}) is Undelivered after {Attempts} attempt(s): {Error}",
                updated.Id, updated.Channel, attemptNumber, result.Error);
        }

        return updated;
    }

    /// <summary>The whole retry rule in one pure function, so it can be tested without a clock, a store or a provider.</summary>
    public static NotificationRecord Decide(
        NotificationRecord notification, DeliveryResult result, int attemptNumber, RetrySettings retry, DateTime nowUtc)
    {
        if (result.IsSuccess)
            return notification with { Status = NotificationStatuses.Sent, AttemptCount = attemptNumber, NextRetryAtUtc = null };

        var retriesDone = attemptNumber - 1; // the first attempt is not a retry
        if (result.IsPermanentError || retriesDone >= retry.MaxRetries)
            return notification with { Status = NotificationStatuses.Undelivered, AttemptCount = attemptNumber, NextRetryAtUtc = null };

        var delaySeconds = retry.DelaysSeconds.Count == 0 ? 0 : retry.DelaysSeconds[Math.Min(retriesDone, retry.DelaysSeconds.Count - 1)];
        return notification with
        {
            Status = NotificationStatuses.Pending,
            AttemptCount = attemptNumber,
            NextRetryAtUtc = nowUtc.AddSeconds(delaySeconds)
        };
    }

    /// <summary>Retries every pending notification whose time has come. Returns how many were attempted.</summary>
    public async Task<int> RunDueRetriesAsync(int batchSize, CancellationToken ct)
    {
        var due = await store.GetDueAsync(clock.GetUtcNow().UtcDateTime, batchSize, ct);
        foreach (var notification in due)
            await AttemptAsync(notification, ct);
        return due.Count;
    }
}
