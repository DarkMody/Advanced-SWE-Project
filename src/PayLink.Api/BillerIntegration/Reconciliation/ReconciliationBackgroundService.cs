using System.Globalization;

namespace PayLink.Api.BillerIntegration.Reconciliation;

public sealed class ReconciliationOptions
{
    /// <summary>Time of day (UTC, HH:mm) when yesterday is reconciled.</summary>
    public string RunAtUtc { get; set; } = "00:30";

    /// <summary>Embedded (default): run here. Publisher: put a request on the broker. Consumer: the reconciliation-worker container.</summary>
    public ReconciliationMode Mode { get; set; } = ReconciliationMode.Embedded;
}

/// <summary>The nightly job. Register with <c>AddBillerBackgroundJobs</c> once the data-layer ports exist.</summary>
public sealed class ReconciliationBackgroundService(
    IServiceScopeFactory scopes,
    ReconciliationOptions options,
    TimeProvider clock,
    ILogger<ReconciliationBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var runAt = TimeOnly.ParseExact(options.RunAtUtc, "HH:mm", CultureInfo.InvariantCulture);

        while (!stoppingToken.IsCancellationRequested)
        {
            var now = clock.GetUtcNow();
            var next = new DateTimeOffset(DateOnly.FromDateTime(now.UtcDateTime).ToDateTime(runAt), TimeSpan.Zero);
            if (next <= now) next = next.AddDays(1);

            await Task.Delay(next - now, clock, stoppingToken);

            try
            {
                var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddDays(-1);
                using var scope = scopes.CreateScope();
                if (options.Mode == ReconciliationMode.Publisher)
                {
                    // Event-driven: the reconciliation-worker container does the work (ADR-005).
                    var request = await scope.ServiceProvider.GetRequiredService<IReconciliationRequestPublisher>()
                        .RequestAsync(day, "nightly", stoppingToken);
                    logger.LogInformation("Nightly reconciliation of {Date} requested ({RequestId})", day, request.RequestId);
                    continue;
                }

                var report = await scope.ServiceProvider.GetRequiredService<ReconciliationService>().RunAsync(day, stoppingToken);
                logger.LogInformation("Reconciliation of {Date}: {Matched} matched, {Resolved} resolved, {Review} need review",
                    day, report.Matched, report.AutoResolved, report.NeedsReview);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Nightly reconciliation failed");
            }
        }
    }
}
