namespace PayLink.Api.Modules.Audit;

public sealed record AuditRecord
{
    public Guid Id { get; init; }
    public Guid? LedgerEntryId { get; init; }
    public Guid? ActorUserId { get; init; }
    public required string ActorType { get; init; }
    public required string Action { get; init; }
    public required string EntityType { get; init; }
    public required string EntityId { get; init; }
    public string? OldValueJson { get; init; }
    public string? NewValueJson { get; init; }
    public required string Reason { get; init; }
    public DateTime OccurredAtUtc { get; init; }
}

public sealed record AuditSearchFilter(
    string? EntityId = null,
    string? PaymentReference = null,
    Guid? ActorUserId = null,
    string? Action = null,
    DateTime? FromUtc = null,
    DateTime? ToUtc = null,
    int Page = 1,
    int PageSize = 50);

public sealed record PagedResult<T>(
    IReadOnlyList<T> Items,
    int Page,
    int PageSize,
    int TotalCount);

public sealed record BillerDailyTotalDto(
    Guid BillerId,
    string BillerCode,
    string BillerName,
    int TotalPaymentCount,
    int CompletedCount,
    int FailedCount,
    decimal CompletedVolume,
    decimal TotalFeeIncome,
    decimal TotalAgentCommissionPaid);

public sealed record DailyTotalsReport(
    string Date,
    string TimeZone,
    DateTime WindowStartUtc,
    DateTime WindowEndUtc,
    int TotalPaymentCount,
    int CompletedPaymentCount,
    int FailedPaymentCount,
    decimal TotalPaymentVolume,
    decimal TotalFeeIncome,
    decimal TotalAgentCommissionPaid,
    IReadOnlyList<BillerDailyTotalDto> ByBiller);
