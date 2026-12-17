using PayLink.Api.BillerIntegration.Callbacks;
using PayLink.Api.BillerIntegration.Contracts;
using PayLink.Api.BillerIntegration.Reconciliation;
using PayLink.Api.BillerIntegration.Requery;

namespace PayLink.Api.BillerIntegration.Ports;

/// <summary>Thrown by a port that Payment Processing or the data layer has not implemented yet.</summary>
public sealed class PortNotImplementedException(string port)
    : NotImplementedException($"{port} is not implemented yet: Payment Processing or the data layer must register an implementation.");

// Registered with TryAdd by AddBillerIntegration, so the application starts (and the ASP.NET Core Development
// environment, which validates the container at startup, does not fail) before the other modules exist.
// A real implementation registered with AddScoped, before or after AddBillerIntegration, replaces the placeholder.

internal sealed class UnimplementedPaymentOutcomeHandler : IPaymentOutcomeHandler
{
    public Task<OutcomeApplication> ApplyAsync(string paymentReference, BillerPaymentResult result, OutcomeSource source, CancellationToken ct) =>
        throw new PortNotImplementedException(nameof(IPaymentOutcomeHandler));
}

internal sealed class UnimplementedUnknownPaymentStore : IUnknownPaymentStore
{
    public Task<IReadOnlyList<UnknownPayment>> GetDueAsync(DateTimeOffset now, int limit, CancellationToken ct) =>
        throw new PortNotImplementedException(nameof(IUnknownPaymentStore));

    public Task ScheduleNextAsync(string reference, int attemptsDone, DateTimeOffset? nextQueryAt, CancellationToken ct) =>
        throw new PortNotImplementedException(nameof(IUnknownPaymentStore));
}

internal sealed class UnimplementedBillerCallbackLog : IBillerCallbackLog
{
    public Task RecordAsync(CallbackRecord record, CancellationToken ct) =>
        throw new PortNotImplementedException(nameof(IBillerCallbackLog));
}

internal sealed class UnimplementedReconciliationPaymentReader : IReconciliationPaymentReader
{
    public Task<IReadOnlyList<PaymentSnapshot>> GetForDayAsync(string billerCode, DateOnly date, CancellationToken ct) =>
        throw new PortNotImplementedException(nameof(IReconciliationPaymentReader));
}

internal sealed class UnimplementedReconciliationStore : IReconciliationStore
{
    public Task SaveAsync(ReconciliationReport report, CancellationToken ct) =>
        throw new PortNotImplementedException(nameof(IReconciliationStore));

    public Task<ReconciliationReport?> GetAsync(DateOnly date, CancellationToken ct) =>
        throw new PortNotImplementedException(nameof(IReconciliationStore));

    public Task<bool> MarkReviewedAsync(Guid itemId, string reviewer, DateTimeOffset at, CancellationToken ct) =>
        throw new PortNotImplementedException(nameof(IReconciliationStore));
}
