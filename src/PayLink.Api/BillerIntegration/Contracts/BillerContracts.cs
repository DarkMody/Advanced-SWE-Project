namespace PayLink.Api.BillerIntegration.Contracts;

/// <summary>
/// What a biller said about a payment, with every protocol detail removed.
/// Payment Processing maps this to the life cycle in section 2.5 (see docs/biller-integration.md).
/// </summary>
public enum BillerOutcome
{
    /// <summary>The biller paid it. SentToBiller -> Completed.</summary>
    Confirmed,

    /// <summary>The biller refused it (or the request was invalid and was not processed). SentToBiller -> Failed, release the hold.</summary>
    Refused,

    /// <summary>The biller accepted it and will answer later (TopUpNet callback). The payment stays SentToBiller.</summary>
    Pending,

    /// <summary>No answer within the timeout, or an answer that cannot be trusted. SentToBiller -> Unknown, the hold stays, re-query later.</summary>
    Unknown,

    /// <summary>The request never reached the biller (connection refused, DNS failure, 503). The biller cannot have processed it: Failed, release the hold.</summary>
    NotReached,

    /// <summary>Status query only: the biller has no record of this reference.</summary>
    NotFound
}

public enum InquiryStatus
{
    /// <summary>The bill exists: amount and customer name are filled in.</summary>
    Found,

    /// <summary>The biller does not know this meter / subscriber / number.</summary>
    NotFound,

    /// <summary>The biller (or the adapter) rejected the request as invalid.</summary>
    Rejected,

    /// <summary>The biller could not be reached or did not answer in time.</summary>
    Unavailable
}

/// <summary>
/// Asks a biller what a customer owes. <paramref name="Fields"/> are keyed by the names in
/// <c>biller_input_fields.field_name</c> (see <see cref="BillerFieldNames"/>); each adapter picks what it needs.
/// </summary>
public sealed record BillInquiryRequest(string BillerCode, IReadOnlyDictionary<string, string> Fields);

public sealed record BillInquiryResult(
    InquiryStatus Status,
    decimal? AmountDue = null,
    string? CustomerName = null,
    string? BillReference = null,
    string? ErrorCode = null,
    string? Message = null)
{
    public static BillInquiryResult Found(decimal amountDue, string customerName, string? billReference = null) =>
        new(InquiryStatus.Found, amountDue, customerName, billReference);

    public static BillInquiryResult NotFound(string? errorCode = null, string? message = null) =>
        new(InquiryStatus.NotFound, ErrorCode: errorCode, Message: message);

    public static BillInquiryResult Rejected(string? errorCode = null, string? message = null) =>
        new(InquiryStatus.Rejected, ErrorCode: errorCode, Message: message);

    public static BillInquiryResult Unavailable(string? errorCode = null, string? message = null) =>
        new(InquiryStatus.Unavailable, ErrorCode: errorCode, Message: message);
}

/// <summary>
/// Sends a payment. <paramref name="Reference"/> is PayLink's unique payment reference (sent to the biller, so a
/// retry is recognised). <paramref name="Amount"/> is always EGP (pounds): converting to another unit is the adapter's job.
/// </summary>
public sealed record BillerPaymentRequest(
    string Reference,
    string BillerCode,
    decimal Amount,
    IReadOnlyDictionary<string, string> Fields);

public sealed record BillerPaymentResult(
    BillerOutcome Outcome,
    string? BillerReference = null,
    string? ErrorCode = null,
    string? Message = null)
{
    public static BillerPaymentResult Confirmed(string? billerReference) => new(BillerOutcome.Confirmed, billerReference);

    public static BillerPaymentResult Refused(string? errorCode, string? message = null) =>
        new(BillerOutcome.Refused, ErrorCode: errorCode, Message: message);

    public static BillerPaymentResult Pending(string? billerReference) => new(BillerOutcome.Pending, billerReference);

    public static BillerPaymentResult Unknown(string? errorCode = null, string? message = null) =>
        new(BillerOutcome.Unknown, ErrorCode: errorCode, Message: message);

    public static BillerPaymentResult NotReached(string? errorCode = null, string? message = null) =>
        new(BillerOutcome.NotReached, ErrorCode: errorCode, Message: message);

    public static BillerPaymentResult NotFound(string? errorCode = null, string? message = null) =>
        new(BillerOutcome.NotFound, ErrorCode: errorCode, Message: message);
}

/// <summary>The names used as keys in <see cref="BillInquiryRequest.Fields"/>; they must match <c>biller_input_fields.field_name</c>.</summary>
public static class BillerFieldNames
{
    public const string MeterNumber = "meter_number";           // ElectroCo
    public const string SubscriberNumber = "subscriber_number"; // AquaCo
    public const string PhoneNumber = "phone_number";           // TopUpNet
}

public class UnknownBillerException(string billerCode)
    : Exception($"No biller is configured or supported with code '{billerCode}'.")
{
    public string BillerCode { get; } = billerCode;
}

public class BillerConfigurationException(string message) : Exception(message);
