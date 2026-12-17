namespace PayLink.Api.BillerIntegration.Adapters.TopUpNet;

// TopUpNet wire types. They never leave this folder.

internal sealed record TopUpNetRequest(string Reference, string PhoneNumber, decimal Amount, string CallbackUrl);

internal sealed record TopUpNetResponse(
    string Status,
    string? Reference,
    string? TopUpNetReference,
    string? Reason,
    DateTimeOffset? CompletedAt,
    string? ErrorCode,
    string? Message);

internal sealed record TopUpNetError(string ErrorCode, string Message);

/// <summary>The body TopUpNet POSTs to our callback URL.</summary>
public sealed record TopUpNetCallbackWire(
    string Reference,
    string TopUpNetReference,
    string Status,
    string? Reason,
    DateTimeOffset? CompletedAt);
