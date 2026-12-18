using PayLink.Api.Shared;

namespace PayLink.Api.Modules.Audit;

public interface IAuditService
{
    Task RecordAsync(
        RequestActor actor,
        string action,
        string entityType,
        string entityId,
        string reason,
        object? oldValue = null,
        object? newValue = null,
        Guid? ledgerEntryId = null,
        CancellationToken ct = default);

    Task<OperationResult<PagedResult<AuditRecord>>> SearchAsync(
        RequestActor actor,
        AuditSearchFilter filter,
        CancellationToken ct = default);

    Task<OperationResult<DailyTotalsReport>> GetDailyTotalsAsync(
        RequestActor actor,
        DateOnly? cairoDate = null,
        CancellationToken ct = default);
}
