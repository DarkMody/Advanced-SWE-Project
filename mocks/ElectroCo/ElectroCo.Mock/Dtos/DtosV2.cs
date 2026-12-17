using System.Text.Json.Serialization;

namespace ElectroCo.Mock.Dtos;

// ElectroCo API v2 contract: snake_case names, amounts in PIASTERS (1 EGP = 100 piasters), every request signed.
public sealed record V2BillResponse(
    [property: JsonPropertyName("meter_no")] string MeterNo,
    [property: JsonPropertyName("holder_name")] string HolderName,
    [property: JsonPropertyName("amount_due_piasters")] long AmountDuePiasters,
    [property: JsonPropertyName("currency")] string Currency,
    [property: JsonPropertyName("bill_ref")] string BillRef);

/// <summary>Fields are nullable so a missing field is a 400, not a silent default.</summary>
public sealed record V2PaymentRequest(
    [property: JsonPropertyName("client_ref")] string? ClientRef,
    [property: JsonPropertyName("meter_no")] string? MeterNo,
    [property: JsonPropertyName("amount_piasters")] long? AmountPiasters);

public sealed record V2PaymentResponse(
    [property: JsonPropertyName("result")] string Result,
    [property: JsonPropertyName("tx_id")] string? TxId,
    [property: JsonPropertyName("processed_at")] DateTimeOffset? ProcessedAt,
    [property: JsonPropertyName("reason_code")] string? ReasonCode,
    [property: JsonPropertyName("reason")] string? Reason);

public sealed record V2Error(
    [property: JsonPropertyName("error_code")] string ErrorCode,
    [property: JsonPropertyName("error_message")] string ErrorMessage);