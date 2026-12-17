using PayLink.Api.BillerIntegration.Contracts;
using PayLink.Api.BillerIntegration.Ports;

namespace PayLink.Api.BillerIntegration.Requery;

/// <summary>An Unknown payment waiting to be asked about. Mirrors <c>payments.query_attempts</c>.</summary>
public sealed record UnknownPayment(string Reference, string BillerCode, int QueryAttempts);

/// <summary>PORT, implemented by the data layer on top of the payments table.</summary>
public interface IUnknownPaymentStore
{
    /// <summary>
    /// Payments whose <c>next_query_at</c> is not null and is at or before <paramref name="now"/>: Unknown ones, and
    /// SentToBiller ones that are waiting for a callback (Payment Processing schedules those too).
    /// </summary>
    Task<IReadOnlyList<UnknownPayment>> GetDueAsync(DateTimeOffset now, int limit, CancellationToken ct);

    /// <summary>Saves <c>query_attempts</c> and <c>next_query_at</c>. A null <paramref name="nextQueryAt"/> means: stop asking.</summary>
    Task ScheduleNextAsync(string reference, int attemptsDone, DateTimeOffset? nextQueryAt, CancellationToken ct);
}

/// <summary>COMMAND: one re-query of one Unknown payment, as an object that can be created now and run later.</summary>
public interface IRequeryCommand
{
    string PaymentReference { get; }

    Task ExecuteAsync(CancellationToken ct);
}

public sealed class RequeryPaymentCommand(
    UnknownPayment payment,
    IBillerGateway gateway,
    IPaymentOutcomeHandler outcomes,
    IUnknownPaymentStore store,
    RetryPolicy policy,
    TimeProvider clock,
    ILogger logger) : IRequeryCommand
{
    public string PaymentReference => payment.Reference;

    public async Task ExecuteAsync(CancellationToken ct)
    {
        var attempts = payment.QueryAttempts + 1;
        var result = await gateway.QueryStatusAsync(payment.BillerCode, payment.Reference, ct);

        if (result.Outcome is BillerOutcome.Confirmed or BillerOutcome.Refused)
        {
            var applied = await outcomes.ApplyAsync(payment.Reference, result, OutcomeSource.Requery, ct);
            await store.ScheduleNextAsync(payment.Reference, attempts, null, ct); // answered: nothing left to ask
            logger.LogInformation("Re-query {Attempt} of payment {Reference} ({Biller}): {Outcome}, applied: {Applied}",
                attempts, payment.Reference, payment.BillerCode, result.Outcome, applied);
            return;
        }

        // Pending, Unknown, NotReached, NotFound: no final answer yet.
        var next = policy.NextQueryAt(attempts, clock.GetUtcNow());
        await store.ScheduleNextAsync(payment.Reference, attempts, next, ct);

        if (next is null)
            logger.LogWarning("Payment {Reference} ({Biller}) is still Unknown after {Attempts} re-queries: it waits for reconciliation",
                payment.Reference, payment.BillerCode, attempts);
        else
            logger.LogInformation("Re-query {Attempt} of payment {Reference} ({Biller}): {Outcome}, next at {Next:u}",
                attempts, payment.Reference, payment.BillerCode, result.Outcome, next);
    }
}

public interface IRequeryCommandFactory
{
    IRequeryCommand Create(UnknownPayment payment);
}

public sealed class RequeryCommandFactory(
    IBillerGateway gateway,
    IPaymentOutcomeHandler outcomes,
    IUnknownPaymentStore store,
    RetryPolicy policy,
    TimeProvider clock,
    ILoggerFactory loggers) : IRequeryCommandFactory
{
    public IRequeryCommand Create(UnknownPayment payment) =>
        new RequeryPaymentCommand(payment, gateway, outcomes, store, policy, clock, loggers.CreateLogger<RequeryPaymentCommand>());
}
