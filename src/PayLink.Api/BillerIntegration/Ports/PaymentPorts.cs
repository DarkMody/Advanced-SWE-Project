using PayLink.Api.BillerIntegration.Contracts;

namespace PayLink.Api.BillerIntegration.Ports;

/// <summary>Why an outcome is being applied to a payment.</summary>
public enum OutcomeSource
{
    /// <summary>A biller called PayLink's callback URL (TopUpNet).</summary>
    Callback,

    /// <summary>The Unknown re-query found the answer.</summary>
    Requery,

    /// <summary>The nightly reconciliation found the answer in the settlement file.</summary>
    Reconciliation
}

public enum OutcomeApplication
{
    /// <summary>The payment moved to Completed or Failed.</summary>
    Applied,

    /// <summary>The payment was already in a final state: nothing changed (duplicate callback, late re-query).</summary>
    AlreadyFinal,

    /// <summary>No payment has this reference.</summary>
    UnknownReference
}

/// <summary>
/// PORT, implemented by Payment Processing (the payment finite-state-machine owner). Biller Integration calls it when a biller's
/// answer arrives outside the normal request/response (callback, re-query, reconciliation).
/// <para>Contract for the implementation:</para>
/// <list type="bullet">
/// <item><description>Only <see cref="BillerOutcome.Confirmed"/> (-> Completed) and <see cref="BillerOutcome.Refused"/> (-> Failed, release the hold) are ever passed.</description></item>
/// <item><description>It must be <b>atomic and idempotent</b>: two concurrent calls for the same payment apply the outcome once; the second returns <see cref="OutcomeApplication.AlreadyFinal"/> and creates no ledger entries.</description></item>
/// <item><description>It accepts a payment in SentToBiller or Unknown (the only states a biller answer is valid in).</description></item>
/// </list>
/// </summary>
public interface IPaymentOutcomeHandler
{
    Task<OutcomeApplication> ApplyAsync(string paymentReference, BillerPaymentResult result, OutcomeSource source, CancellationToken ct);
}
