using System.Diagnostics;
using System.Text.Json;
using PayLink.Api.BillerIntegration.Contracts;
using PayLink.Api.BillerIntegration.Requery;
using PayLink.Api.Modules.Notifications.Eventing;

namespace PayLink.Api.Payments;

/// <summary>One normalized command from either a customer or an agent terminal.</summary>
public sealed record PaymentCommand(
    Guid CustomerAccountId,
    Guid? InitiatingAgentAccountId,
    Guid ServiceId,
    string BillerCode,
    string IdempotencyKey,
    string RequestHash,
    string CustomerInputData,
    decimal PrincipalAmount,
    decimal FeeAmount,
    decimal AgentCommissionAmount);

public sealed record PaymentSnapshot(
    Guid Id,
    string PaymentReference,
    PaymentState State,
    decimal PrincipalAmount,
    decimal FeeAmount,
    decimal TotalAmount,
    string CustomerInputData,
    Guid ServiceId,
    string BillerCode,
    string? BillerReference = null,
    string? FailureReason = null,
    Guid? CustomerAccountId = null);

public enum SubmissionKind { Created, Duplicate, Rejected }

public sealed record SubmissionResult(SubmissionKind Kind, PaymentSnapshot Payment, string? RejectionReason = null);

/// <summary>
/// Persistence boundary shared with Member 2. TryBeginAsync must be one database transaction:
/// unique (customer_id, key), request-hash comparison, fraud counters, wallet row lock,
/// available-funds check, hold ledger writes, payment row and status history.
/// It must commit the hold before returning Created, so the biller is never called first.
/// </summary>
public interface IPaymentWorkflowStore
{
    Task<SubmissionResult> TryBeginAsync(
        PaymentCommand command,
        FraudCheck fraudChecks,
        CancellationToken cancellationToken);

    /// <summary>
    /// The only way a payment changes state: atomically moves money, state history and audit.
    /// Applied is false (and nothing changes) when the payment is already final or already there.
    /// </summary>
    Task<(PaymentSnapshot Payment, bool Applied)> MoveAsync(
        Guid paymentId, PaymentState target, string reason, string? billerReference, CancellationToken cancellationToken);

    Task<PaymentSnapshot> GetAsync(Guid paymentId, CancellationToken cancellationToken);
}

/// <summary>
/// Coordinates the 2.2 payment steps. The store owns atomic money/state changes; this service
/// owns ordering and never keeps a database transaction open while waiting on a biller.
/// </summary>
public sealed class PaymentProcessingService(
    IPaymentWorkflowStore store,
    IBillerGateway billers,
    IUnknownPaymentStore requeries,
    RetryPolicy retryPolicy,
    TimeProvider clock,
    FraudCheck fraudChecks,
    ILogger<PaymentProcessingService> logger,
    IPaymentEventPublisher? events = null)
{
    public async Task<PaymentSnapshot> ProcessAsync(PaymentCommand command, CancellationToken cancellationToken = default)
    {
        ValidateCommand(command);

        // The store serializes this operation against duplicate keys and concurrent wallet spends.
        var submission = await store.TryBeginAsync(command, fraudChecks, cancellationToken);
        if (submission.Kind == SubmissionKind.Rejected)
            await PublishAsync(submission.Payment, submission.RejectionReason);
        if (submission.Kind is SubmissionKind.Duplicate or SubmissionKind.Rejected)
            return submission.Payment;

        // A committed payment continues even if the HTTP caller disconnects; stopping here would strand a hold.
        var id = submission.Payment.Id;
        var payment = (await store.MoveAsync(id, PaymentState.SentToBiller, "Request sent to biller.", null, CancellationToken.None)).Payment;

        // Scheduled before the call, so a crash in the middle of it cannot leave the payment stranded.
        await requeries.ScheduleNextAsync(payment.PaymentReference, 0, retryPolicy.FirstQueryAt(clock.GetUtcNow()), CancellationToken.None);

        BillerPaymentResult result;
        try
        {
            var fields = JsonSerializer.Deserialize<Dictionary<string, string>>(payment.CustomerInputData) ?? [];
            result = await billers.PayAsync(
                new BillerPaymentRequest(payment.PaymentReference, payment.BillerCode, payment.PrincipalAmount, fields),
                CancellationToken.None);
        }
        catch (Exception exception) when (exception is UnknownBillerException or BillerConfigurationException)
        {
            // Thrown before anything is sent, so releasing the hold is safe.
            LogIntegrationError(exception, id, "Biller is not configured");
            result = BillerPaymentResult.NotReached(message: "Biller integration is unavailable.");
        }
        catch (Exception exception)
        {
            LogIntegrationError(exception, id, "Unexpected biller failure; outcome is uncertain");
            result = BillerPaymentResult.Unknown(message: "Unexpected biller failure.");
        }

        var (target, reason) = result.Outcome switch
        {
            BillerOutcome.Confirmed => (PaymentState.Completed, "Biller confirmed."),
            BillerOutcome.Refused or BillerOutcome.NotReached =>
                (PaymentState.Failed, result.Message ?? $"Biller refused the payment ({result.ErrorCode})."),
            BillerOutcome.Pending => (PaymentState.SentToBiller, "Accepted; waiting for the biller."),
            _ => (PaymentState.Unknown, "No final answer from the biller; funds remain held.")
        };

        // For Pending this changes nothing and returns the current row (a callback may already have finished it).
        var (final, applied) = await store.MoveAsync(id, target, reason, result.BillerReference, CancellationToken.None);

        // Observer entry point: tell the notification side once, only when the state really changed.
        if (applied)
            await PublishAsync(final, reason);
        return final;
    }

    /// <summary>A notification problem (broker down, provider down) must never undo or fail a payment (hard case 5).</summary>
    private async Task PublishAsync(PaymentSnapshot payment, string? reason)
    {
        if (events is null)
            return;
        try
        {
            await events.PublishAsync(payment, reason, CancellationToken.None);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not publish the payment event. PaymentId={PaymentId}", payment.Id);
        }
    }

    private static void ValidateCommand(PaymentCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.CustomerAccountId == Guid.Empty || command.ServiceId == Guid.Empty ||
            command.InitiatingAgentAccountId == Guid.Empty)
            throw new ArgumentException("Customer account and service are required.", nameof(command));
        if (string.IsNullOrWhiteSpace(command.BillerCode) || string.IsNullOrWhiteSpace(command.IdempotencyKey) ||
            string.IsNullOrWhiteSpace(command.RequestHash))
            throw new ArgumentException("Biller code, idempotency key, and request hash are required.", nameof(command));
        if (command.PrincipalAmount <= 0 || command.FeeAmount < 0 || command.AgentCommissionAmount < 0)
            throw new ArgumentOutOfRangeException(nameof(command), "Principal must be positive; fee and commission may be zero but cannot be negative.");

        if (command.PrincipalAmount > decimal.MaxValue - command.FeeAmount)
            throw new ArgumentOutOfRangeException(nameof(command), "Principal plus fee is outside the supported decimal range.");
    }

    private void LogIntegrationError(Exception exception, Guid paymentId, string outcome) =>
        logger.LogWarning(
            "Payment integration event. PaymentId={PaymentId} TraceId={TraceId} Outcome={Outcome} ExceptionType={ExceptionType}",
            paymentId,
            Activity.Current?.TraceId.ToString() ?? "unavailable",
            outcome,
            exception.GetType().Name);
}
