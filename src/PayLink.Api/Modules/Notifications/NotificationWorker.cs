using Microsoft.Extensions.Logging;
using PayLink.Api.Modules.Notifications.Eventing;

namespace PayLink.Api.Modules.Notifications;

public enum NotificationMode
{
    /// <summary>Publishes and consumes in the same process (local runs and tests).</summary>
    Embedded,

    /// <summary>Only publishes to the broker. The API container in docker compose.</summary>
    Publisher,

    /// <summary>Only consumes from the broker and sends. The notifications-worker container in docker compose.</summary>
    Consumer
}

public sealed record NotificationOptions(NotificationMode Mode, int SweepIntervalSeconds = 5, int RetryBatchSize = 50);

/// <summary>
/// Background consumer of payment events plus the retry sweeper. It runs in Embedded and Consumer mode.
/// </summary>
public sealed class NotificationWorker(
    IEventBus bus,
    IPaymentEventSubject subject,
    NotificationDelivery delivery,
    NotificationOptions options,
    ILogger<NotificationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Notification worker started in {Mode} mode.", options.Mode);
        var consumer = $"{Environment.MachineName}-{Guid.NewGuid():N}"[..24];

        var consuming = bus.SubscribeAsync(EventStreams.PaymentEvents, EventStreams.NotificationGroup, consumer, HandleAsync, stoppingToken);
        var sweeping = SweepAsync(stoppingToken);
        await Task.WhenAll(consuming, sweeping);
    }

    private async Task HandleAsync(string payload, CancellationToken ct)
    {
        var paymentEvent = PaymentStateChangedEvent.Deserialize(payload);
        if (paymentEvent is null)
        {
            logger.LogError("Ignoring an unreadable payment event.");
            return;
        }

        await subject.NotifyAsync(paymentEvent, ct);
    }

    private async Task SweepAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await delivery.RunDueRetriesAsync(options.RetryBatchSize, ct);
                await Task.Delay(TimeSpan.FromSeconds(options.SweepIntervalSeconds), ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Notification retry sweep failed; trying again soon.");
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(options.SweepIntervalSeconds), ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }
}
