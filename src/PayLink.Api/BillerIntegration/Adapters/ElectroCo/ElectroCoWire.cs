namespace PayLink.Api.BillerIntegration.Adapters.ElectroCo;

// ElectroCo API v1 wire types. They never leave this folder: when ElectroCo changes its API (v2), only this folder changes.

internal sealed record ElectroCoBill(string MeterNumber, string CustomerName, decimal AmountDue, string Currency, string BillId);

internal sealed record ElectroCoPaymentRequest(string Reference, string MeterNumber, decimal Amount);

internal sealed record ElectroCoPaymentResponse(string Status, string? ElectroCoReference, DateTimeOffset? PaidAt, string? ErrorCode, string? Message);

internal sealed record ElectroCoError(string ErrorCode, string Message);
