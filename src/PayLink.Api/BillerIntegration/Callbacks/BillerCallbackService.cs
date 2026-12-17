using PayLink.Api.BillerIntegration.Contracts;
using PayLink.Api.BillerIntegration.Ports;

namespace PayLink.Api.BillerIntegration.Callbacks;

public enum CallbackDisposition
{
    /// <summary>The callback completed or failed the payment.</summary>
    Applied,

    /// <summary>The payment was already final: ignored and logged (US-24, hard case #6).</summary>
    Duplicate,

    /// <summary>No payment has this reference: rejected and logged (US-23).</summary>
    UnknownReference
}

/// <summary>One row of <c>biller_callbacks</c>. <see cref="Result"/> is SUCCESS or FAILED.</summary>
public sealed record CallbackRecord(
    string PaymentReference,
    string BillerCode,
    string? ExternalReference,
    string Result,
    string Payload,
    bool IsDuplicate,
    DateTimeOffset ReceivedAt);

/// <summary>PORT, implemented by the data layer: stores every callback in <c>biller_callbacks</c> (resolving payment_id from the reference).</summary>
public interface IBillerCallbackLog
{
    Task RecordAsync(CallbackRecord record, CancellationToken ct);
}

/// <summary>
/// Protocol-free callback handling shared by every biller that calls back. The biller-specific endpoint (in the biller's
/// adapter folder) translates its payload and calls this.
/// </summary>
public sealed class BillerCallbackService(
    IPaymentOutcomeHandler handler,
    IBillerCallbackLog callbackLog,
    TimeProvider clock,
    ILogger<BillerCallbackService> logger)
{
    /// <param name="result">Confirmed (biller says success) or Refused (biller says failed).</param>
    public async Task<CallbackDisposition> ProcessAsync(
        string billerCode,
        string paymentReference,
        string? externalReference,
        BillerPaymentResult result,
        string rawPayload,
        CancellationToken ct)
    {
        if (result.Outcome is not (BillerOutcome.Confirmed or BillerOutcome.Refused))
            throw new ArgumentException("A callback must carry a final result (Confirmed or Refused).", nameof(result));

        // The handler decides atomically whether this is the first answer or a duplicate.
        var applied = await handler.ApplyAsync(paymentReference, result, OutcomeSource.Callback, ct);

        if (applied == OutcomeApplication.UnknownReference)
        {
            // biller_callbacks.payment_id is required, so a callback for an unknown payment can only be logged.
            logger.LogWarning("Rejected {Biller} callback for unknown payment reference {Reference}: {Payload}", billerCode, paymentReference, rawPayload);
            return CallbackDisposition.UnknownReference;
        }

        var duplicate = applied == OutcomeApplication.AlreadyFinal;
        if (duplicate)
            logger.LogInformation("Ignored duplicate {Biller} callback for payment {Reference}", billerCode, paymentReference);

        await callbackLog.RecordAsync(new CallbackRecord(
            paymentReference,
            billerCode,
            externalReference,
            result.Outcome == BillerOutcome.Confirmed ? "SUCCESS" : "FAILED",
            rawPayload,
            duplicate,
            clock.GetUtcNow()), ct);

        return duplicate ? CallbackDisposition.Duplicate : CallbackDisposition.Applied;
    }
}
