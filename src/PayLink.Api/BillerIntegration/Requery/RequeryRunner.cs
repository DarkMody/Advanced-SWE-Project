namespace PayLink.Api.BillerIntegration.Requery;

/// <summary>COMMAND invoker: finds the payments that are due, creates a command for each and runs it. One failing command does not stop the others.</summary>
public sealed class RequeryRunner(
    IUnknownPaymentStore store,
    IRequeryCommandFactory commands,
    TimeProvider clock,
    ILogger<RequeryRunner> logger)
{
    /// <returns>How many commands ran without an error.</returns>
    public async Task<int> RunDueAsync(int batchSize, CancellationToken ct)
    {
        var due = await store.GetDueAsync(clock.GetUtcNow(), batchSize, ct);
        var succeeded = 0;

        foreach (var payment in due)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await commands.Create(payment).ExecuteAsync(ct);
                succeeded++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The payment stays due and is tried again on the next poll.
                logger.LogError(ex, "Re-query of payment {Reference} ({Biller}) failed", payment.Reference, payment.BillerCode);
            }
        }

        return succeeded;
    }
}

/// <summary>Polls for due re-queries. Register with <c>AddBillerBackgroundJobs</c> once the data-layer ports exist.</summary>
public sealed class RequeryBackgroundService(
    IServiceScopeFactory scopes,
    RequeryOptions options,
    ILogger<RequeryBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, options.PollSeconds)));

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<RequeryRunner>().RunDueAsync(options.BatchSize, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Re-query poll failed");
            }
        }
    }
}
