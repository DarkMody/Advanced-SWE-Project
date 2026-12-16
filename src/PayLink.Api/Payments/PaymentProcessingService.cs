using System.Diagnostics;
using Microsoft.Extensions.Logging;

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

public enum BillerResponseStatus { Confirmed, AcceptedAsync, Refused, Timeout, Unavailable }

/// <summary>Normalized adapter result; protocol-specific REST/SOAP details stay in integrations.</summary>
public sealed record BillerResponse(
    BillerResponseStatus Status,
    string? BillerReference = null,
    string? Message = null,
    string? RawPayload = null);

/// <summary>Payment data exposed to adapters without making them depend on database entities.</summary>
public sealed record BillerPayment(
    Guid PaymentId,
    string PaymentReference,
    Guid ServiceId,
    string CustomerInputData,
    decimal PrincipalAmount,
    decimal FeeAmount,
    decimal TotalAmount);

/// <summary>Matches the shared class diagram and is implemented by Member 3's biller adapters.</summary>
public interface IBillerAdapter
{
    string BillerCode { get; }
    Task<BillerResponse> PayAsync(BillerPayment payment, CancellationToken cancellationToken);
    Task<BillerResponse> QueryStatusAsync(BillerPayment payment, CancellationToken cancellationToken);
}

public interface IBillerAdapterResolver
{
    IBillerAdapter Resolve(string billerCode);
}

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
    string? FailureReason = null)
{
    public BillerPayment ToBillerPayment() => new(Id, PaymentReference, ServiceId, CustomerInputData,
        PrincipalAmount, FeeAmount, TotalAmount);
}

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

    Task<PaymentSnapshot> MarkSentToBillerAsync(Guid paymentId, CancellationToken cancellationToken);
    Task<PaymentSnapshot> MarkUnknownAsync(Guid paymentId, string reason, CancellationToken cancellationToken);
    Task<PaymentSnapshot> CompleteAsync(Guid paymentId, string? billerReference, CancellationToken cancellationToken);
    Task<PaymentSnapshot> FailAndReleaseAsync(Guid paymentId, string reason, CancellationToken cancellationToken);
    Task<PaymentSnapshot> GetAsync(Guid paymentId, CancellationToken cancellationToken);
}

/// <summary>
/// Coordinates the 2.2 payment steps. The store owns atomic money/state changes; this service
/// owns ordering and never keeps a database transaction open while waiting on a biller.
/// </summary>
public sealed class PaymentProcessingService(
    IPaymentWorkflowStore store,
    IBillerAdapterResolver adapterResolver,
    FraudCheck fraudChecks,
    ILogger<PaymentProcessingService> logger)
{
    public async Task<PaymentSnapshot> ProcessAsync(PaymentCommand command, CancellationToken cancellationToken = default)
    {
        ValidateCommand(command);

        // The store serializes this operation against duplicate keys and concurrent wallet spends.
        var submission = await store.TryBeginAsync(command, fraudChecks, cancellationToken);
        if (submission.Kind is SubmissionKind.Duplicate or SubmissionKind.Rejected)
            return submission.Payment;

        // A committed payment continues even if the HTTP caller disconnects; stopping here
        // would strand a hold. Resolve first so a local configuration error can safely release it.
        IBillerAdapter adapter;
        try
        {
            adapter = adapterResolver.Resolve(submission.Payment.BillerCode);
        }
        catch (Exception exception)
        {
            // No outbound call was possible, so this hold is safe to release as a failure.
            LogIntegrationError(exception, submission.Payment.Id, "Adapter resolution failed before dispatch");
            return await store.FailAndReleaseAsync(submission.Payment.Id,
                "Biller integration is unavailable.", CancellationToken.None);
        }

        var payment = await store.MarkSentToBillerAsync(submission.Payment.Id, CancellationToken.None);
        BillerResponse response;

        try
        {
            response = await adapter.PayAsync(payment.ToBillerPayment(), CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            response = new BillerResponse(BillerResponseStatus.Timeout);
        }
        catch (TimeoutException exception)
        {
            LogIntegrationError(exception, payment.Id, "Biller request timed out");
            response = new BillerResponse(BillerResponseStatus.Timeout);
        }
        catch (HttpRequestException exception)
        {
            LogIntegrationError(exception, payment.Id, "Biller transport failed");
            response = new BillerResponse(BillerResponseStatus.Unavailable);
        }
        catch (Exception exception)
        {
            // Once a request may have left PayLink, an unexpected adapter failure is uncertain.
            // Do not release funds until a query or reconciliation confirms the biller result.
            LogIntegrationError(exception, payment.Id, "Unexpected biller adapter failure; outcome is uncertain");
            response = new BillerResponse(BillerResponseStatus.Unavailable);
        }

        return response.Status switch
        {
            BillerResponseStatus.Confirmed => await store.CompleteAsync(payment.Id, response.BillerReference, CancellationToken.None),
            BillerResponseStatus.AcceptedAsync => payment,
            BillerResponseStatus.Refused => await store.FailAndReleaseAsync(payment.Id,
                response.Message ?? "Biller refused the payment.", CancellationToken.None),
            BillerResponseStatus.Timeout or BillerResponseStatus.Unavailable => await store.MarkUnknownAsync(payment.Id,
                response.Status == BillerResponseStatus.Timeout
                    ? "Biller response timed out; payment outcome is unknown and funds remain held."
                    : "Biller is unavailable; payment outcome is unknown and funds remain held.",
                CancellationToken.None),
            _ => throw new ArgumentOutOfRangeException(nameof(response), "Unsupported biller response status.")
        };
    }

    /// <summary>Callback entry point used by Member 3 after validating and recording the callback.</summary>
    public async Task<PaymentSnapshot> ApplyCallbackAsync(Guid paymentId, bool succeeded, string? billerReference,
        string? failureReason, CancellationToken cancellationToken = default)
    {
        var payment = await store.GetAsync(paymentId, cancellationToken);
        var targetState = succeeded ? PaymentState.Completed : PaymentState.Failed;

        // A callback can arrive after a retry or a previous callback has already finalized
        // the payment. Return the current result instead of applying a stale outcome.
        if (payment.State is PaymentState.Completed or PaymentState.Rejected or PaymentState.Refunded)
            return payment;

        if (!PaymentStatePolicy.CanTransition(payment.State, targetState))
            throw new InvalidPaymentTransitionException(payment.State, targetState);

        // The store must still condition this update on the prior state in its transaction;
        // the read above makes sequential duplicates cheap but cannot close a database race.
        return succeeded
            ? await store.CompleteAsync(paymentId, billerReference, cancellationToken)
            : await store.FailAndReleaseAsync(paymentId, failureReason ?? "Biller reported failure.", cancellationToken);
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
