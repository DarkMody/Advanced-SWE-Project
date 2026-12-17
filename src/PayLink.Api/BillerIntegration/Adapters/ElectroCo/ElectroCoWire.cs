using System.Text.Json.Serialization;

namespace PayLink.Api.BillerIntegration.Adapters.ElectroCo;

// ElectroCo API v2 wire types: snake_case names, amounts in piasters. They never leave this folder.

internal sealed record ElectroCoBill(
    [property: JsonPropertyName("meter_no")] string MeterNo,
    [property: JsonPropertyName("holder_name")] string HolderName,
    [property: JsonPropertyName("amount_due_piasters")] long AmountDuePiasters,
    [property: JsonPropertyName("currency")] string Currency,
    [property: JsonPropertyName("bill_ref")] string BillRef);

internal sealed record ElectroCoPaymentRequest(
    [property: JsonPropertyName("client_ref")] string ClientRef,
    [property: JsonPropertyName("meter_no")] string MeterNo,
    [property: JsonPropertyName("amount_piasters")] long AmountPiasters);

internal sealed record ElectroCoPaymentResponse(
    [property: JsonPropertyName("result")] string Result,
    [property: JsonPropertyName("tx_id")] string? TxId,
    [property: JsonPropertyName("processed_at")] DateTimeOffset? ProcessedAt,
    [property: JsonPropertyName("reason_code")] string? ReasonCode,
    [property: JsonPropertyName("reason")] string? Reason);

internal sealed record ElectroCoError(
    [property: JsonPropertyName("error_code")] string ErrorCode,
    [property: JsonPropertyName("error_message")] string ErrorMessage);
