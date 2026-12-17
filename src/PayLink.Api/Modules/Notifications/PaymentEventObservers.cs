using Microsoft.Extensions.Logging;
using PayLink.Api.Modules.Notifications.Eventing;
using PayLink.Api.Persistence;

namespace PayLink.Api.Modules.Notifications;

/// <summary>Observer pattern: something that wants to know when a payment changes state.</summary>
public interface IPaymentEventObserver
{
    string Name { get; }

    Task OnPaymentEventAsync(PaymentStateChangedEvent paymentEvent, CancellationToken ct);
}

/// <summary>Observer pattern: the subject. It tells every observer, and one failing observer never blocks the others.</summary>
public interface IPaymentEventSubject
{
    void Attach(IPaymentEventObserver observer);

    void Detach(IPaymentEventObserver observer);

    /// <summary>Throws an <see cref="AggregateException"/> after all observers ran, if any of them failed (the broker then redelivers).</summary>
    Task NotifyAsync(PaymentStateChangedEvent paymentEvent, CancellationToken ct);
}

public sealed class PaymentEventSubject : IPaymentEventSubject
{
    private readonly object _gate = new();
    private readonly List<IPaymentEventObserver> _observers = [];
    private readonly ILogger<PaymentEventSubject> _logger;

    public PaymentEventSubject(IEnumerable<IPaymentEventObserver> observers, ILogger<PaymentEventSubject> logger)
    {
        _logger = logger;
        _observers.AddRange(observers);
    }

    public void Attach(IPaymentEventObserver observer)
    {
        lock (_gate)
        {
            if (!_observers.Contains(observer))
                _observers.Add(observer);
        }
    }

    public void Detach(IPaymentEventObserver observer)
    {
        lock (_gate)
        {
            _observers.Remove(observer);
        }
    }

    public async Task NotifyAsync(PaymentStateChangedEvent paymentEvent, CancellationToken ct)
    {
        IPaymentEventObserver[] snapshot;
        lock (_gate)
        {
            snapshot = [.. _observers];
        }

        var failures = new List<Exception>();
        foreach (var observer in snapshot)
        {
            try
            {
                await observer.OnPaymentEventAsync(paymentEvent, ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogWarning(exception, "Observer {Observer} failed for payment {Reference}.", observer.Name, paymentEvent.PaymentReference);
                failures.Add(exception);
            }
        }

        if (failures.Count > 0)
            throw new AggregateException("One or more notification observers failed.", failures);
    }
}

/// <summary>
/// A concrete observer: it turns a payment event into one notification on one channel and sends it.
/// SMS and Push are two instances of this class; a new channel is a new <see cref="Channels.INotificationChannel"/>.
/// It is idempotent: a repeated event creates no second notification.
/// </summary>
public sealed class ChannelNotificationObserver(
    string channelName,
    IMessageTemplates templates,
    INotificationStore store,
    IPayLinkStore accounts,
    NotificationDelivery delivery,
    NotificationSettings settings,
    TimeProvider clock,
    ILogger<ChannelNotificationObserver> logger) : IPaymentEventObserver
{
    public string Name => $"{channelName}-notifications";

    public async Task OnPaymentEventAsync(PaymentStateChangedEvent e, CancellationToken ct)
    {
        var eventType = templates.EventTypeFor(e.State);
        var body = templates.Render(channelName, e);
        if (eventType is null || body is null)
            return; // this channel has nothing to say about this state

        var bundle = await accounts.GetAccountBundleAsync(e.CustomerAccountId, ct);
        if (bundle is null)
        {
            logger.LogWarning("No account {AccountId} for payment {Reference}; nothing to send.", e.CustomerAccountId, e.PaymentReference);
            return;
        }

        if (string.Equals(channelName, NotificationChannels.Email, StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrWhiteSpace(bundle.Value.User.EmailAddress))
        {
            logger.LogDebug("Account {AccountId} has no email address; email notification for payment {Reference} was skipped.",
                e.CustomerAccountId, e.PaymentReference);
            return;
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var retry = await settings.GetAsync(ct);

        // If this process dies before the attempt below finishes, the retry worker still finds the row.
        var safetyNet = now.AddSeconds(retry.DelaysSeconds.Count == 0 ? 30 : retry.DelaysSeconds[0]);
        var notification = new NotificationRecord
        {
            Id = Guid.NewGuid(),
            UserId = bundle.Value.User.Id,
            PaymentId = e.PaymentId,
            Channel = channelName,
            EventType = eventType,
            RenderedBody = body,
            Status = NotificationStatuses.Pending,
            AttemptCount = 0,
            NextRetryAtUtc = safetyNet,
            CreatedAtUtc = now
        };

        if (!await store.TryCreateAsync(notification, ct))
        {
            logger.LogInformation("Duplicate {EventType} for payment {Reference} on {Channel}; ignored.", eventType, e.PaymentReference, channelName);
            return;
        }

        await delivery.AttemptAsync(notification, ct);
    }
}
