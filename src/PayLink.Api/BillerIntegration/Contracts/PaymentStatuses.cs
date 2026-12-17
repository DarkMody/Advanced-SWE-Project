namespace PayLink.Api.BillerIntegration.Contracts;

/// <summary>The payment states of section 2.5 as stored in <c>payments.status</c>. Payment Processing owns them; Reconciliation only reads them.</summary>
public static class PaymentStatuses
{
    public const string Initiated = "Initiated";
    public const string FundsHeld = "FundsHeld";
    public const string SentToBiller = "SentToBiller";
    public const string Completed = "Completed";
    public const string Failed = "Failed";
    public const string Unknown = "Unknown";
    public const string Rejected = "Rejected";
    public const string Refunded = "Refunded";
}
