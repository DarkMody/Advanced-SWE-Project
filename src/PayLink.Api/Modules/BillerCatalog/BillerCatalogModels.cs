namespace PayLink.Api.Modules.BillerCatalog;

public sealed record Biller
{
    public Guid Id { get; init; }
    public required string Code { get; init; }
    public required string Name { get; init; }
    public required string ProtocolType { get; init; }
    public bool IsActive { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public IReadOnlyList<BillerServiceItem> Services { get; init; } = [];
}

public sealed record BillerServiceItem
{
    public Guid Id { get; init; }
    public Guid BillerId { get; init; }
    public required string Name { get; init; }
    public required string ServiceType { get; init; }
    public required string RequiredFieldsSchema { get; init; }
    public decimal MinAmount { get; init; }
    public decimal MaxAmount { get; init; }
    public bool IsActive { get; init; }
}

public sealed record FeeRule
{
    public Guid Id { get; init; }
    public Guid ServiceId { get; init; }
    public required string CalculationType { get; init; }
    public decimal? FixedAmount { get; init; }
    public decimal? PercentageRate { get; init; }
    public decimal? MinFeeAmount { get; init; }
    public decimal? TierThreshold { get; init; }
    public decimal? TierLowFee { get; init; }
    public decimal? TierHighFee { get; init; }
    public int Version { get; init; }
    public DateTime EffectiveFromUtc { get; init; }
    public DateTime? EffectiveToUtc { get; init; }
    public DateTime UpdatedAtUtc { get; init; }
}

public sealed record Promotion
{
    public Guid Id { get; init; }
    public Guid BillerId { get; init; }
    public required string Name { get; init; }
    public DateTime StartDateUtc { get; init; }
    public DateTime EndDateUtc { get; init; }
    public bool IsActive { get; init; }
}

public sealed record PaymentLimit
{
    public Guid Id { get; init; }
    public required string VerificationLevel { get; init; }
    public decimal MinPaymentAmount { get; init; }
    public decimal MaxPaymentAmount { get; init; }
    public decimal DailyLimitAmount { get; init; }
    public int Version { get; init; }
}

public sealed record SystemConfigurationItem
{
    public required string ConfigKey { get; init; }
    public required string ConfigValue { get; init; }
    public required string Description { get; init; }
    public int Version { get; init; }
    public DateTime UpdatedAtUtc { get; init; }
}

public sealed record CreateBillerRequest(
    string Code,
    string Name,
    string ProtocolType,
    string Reason);

public sealed record UpdateBillerRequest(
    string Name,
    string ProtocolType,
    string Reason);

public sealed record SetStatusRequest(
    bool IsActive,
    string Reason);

public sealed record CreateServiceRequest(
    string Name,
    string ServiceType,
    string RequiredFieldsSchema,
    decimal MinAmount,
    decimal MaxAmount,
    string Reason);

public sealed record UpdateServiceRequest(
    string Name,
    string ServiceType,
    string RequiredFieldsSchema,
    decimal MinAmount,
    decimal MaxAmount,
    string Reason);

public sealed record UpdateFeeRuleRequest(
    string CalculationType,
    decimal? FixedAmount,
    decimal? PercentageRate,
    decimal? MinFeeAmount,
    decimal? TierThreshold,
    decimal? TierLowFee,
    decimal? TierHighFee,
    int ExpectedVersion,
    string Reason);

public sealed record UpsertPromotionRequest(
    Guid BillerId,
    string Name,
    DateTime StartDateUtc,
    DateTime EndDateUtc,
    bool IsActive,
    string Reason);

public sealed record UpdatePaymentLimitRequest(
    decimal MinPaymentAmount,
    decimal MaxPaymentAmount,
    decimal DailyLimitAmount,
    int ExpectedVersion,
    string Reason);

public sealed record UpdateSystemConfigRequest(
    string ConfigValue,
    int ExpectedVersion,
    string Reason);
