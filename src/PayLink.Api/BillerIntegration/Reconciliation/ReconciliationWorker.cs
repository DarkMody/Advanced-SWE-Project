using PayLink.Api.Modules.Notifications.Eventing;

namespace PayLink.Api.BillerIntegration.Reconciliation;

/// <summary>
/// The reconciliation-worker container: reads "reconcile this day" requests from the broker, runs the reconciliation and
/// announces the result. Delivery is at least once, which is safe: a re-run replaces the day's report, and the payment
/// outcome handler applies a final answer only once (second call returns AlreadyFinal).
/// If the run throws, the broker delivers the request again; after 5 failures it goes to "&lt;stream&gt;.dead".
/// </summary>
public sealed class ReconciliationWorker(
    IEventBus bus,
    IServiceScopeFactory scopes,
    TimeProvider clock,
    ILogger<ReconciliationWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Reconciliation worker started.");
        var consumer = $"{Environment.MachineName}-{Guid.NewGuid():N}"[..24];
        await bus.SubscribeAsync(ReconciliationStreams.Requests, ReconciliationStreams.Group, consumer, HandleAsync, stoppingToken);
    }

    public async Task HandleAsync(string payload, CancellationToken ct)
    {
        var request = ReconciliationRequestedEvent.Deserialize(payload);
        if (request is null)
        {
            logger.LogError("Ignoring an unreadable reconciliation request.");
            return; // acknowledged: retrying an unreadable message never helps
        }

        ReconciliationReport report;
        using (var scope = scopes.CreateScope())
        {
            report = await scope.ServiceProvider.GetRequiredService<ReconciliationService>().RunAsync(request.Date, ct);
        }

        logger.LogInformation("Reconciliation of {Date} (request {RequestId}, by {By}): {Matched} matched, {Resolved} resolved, {Review} need review",
            request.Date, request.RequestId, request.RequestedBy, report.Matched, report.AutoResolved, report.NeedsReview);

        try
        {
            var done = new ReconciliationCompletedEvent(
                request.RequestId, request.Date, report.Matched, report.AutoResolved, report.NeedsReview, clock.GetUtcNow());
            await bus.PublishAsync(ReconciliationStreams.Completed, done.Serialize(), ct);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The report is saved; only the announcement failed. Do not run the whole reconciliation again for that.
            logger.LogWarning(exception, "Could not announce the reconciliation of {Date}.", request.Date);
        }
    }
}
