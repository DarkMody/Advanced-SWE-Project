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
