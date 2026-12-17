using System.Text.Json;
using PayLink.Api.Persistence;
using PayLink.Api.Shared;

namespace PayLink.Api.Modules.Audit;

public sealed class AuditService(IPayLinkStore store) : IAuditService
{
    public Task RecordAsync(
        RequestActor actor,
        string action,
        string entityType,
        string entityId,
        string reason,
        object? oldValue = null,
        object? newValue = null,
        Guid? ledgerEntryId = null,
        CancellationToken ct = default)
    {
        var record = new AuditRecord
        {
            Id = Guid.NewGuid(),
            LedgerEntryId = ledgerEntryId,
            ActorUserId = actor.UserId,
            ActorType = actor.ActorType,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            OldValueJson = oldValue is null ? null : JsonSerializer.Serialize(oldValue),
            NewValueJson = newValue is null ? null : JsonSerializer.Serialize(newValue),
            Reason = string.IsNullOrWhiteSpace(reason) ? "System action" : reason.Trim(),
            OccurredAtUtc = DateTime.UtcNow
        };
        return store.InsertAuditRecordAsync(record, ct);
    }

    public async Task<OperationResult<PagedResult<AuditRecord>>> SearchAsync(
        RequestActor actor,
        AuditSearchFilter filter,
        CancellationToken ct = default)
    {
        if (!string.Equals(actor.Role, "Admin", StringComparison.OrdinalIgnoreCase))
        {
            await RecordAsync(
                actor,
                "AccessDenied",
                "AuditLog",
                "search",
                $"Unauthorized attempt to search audit log with role '{actor.Role}'.",
                ct: ct);

            return OperationResult<PagedResult<AuditRecord>>.Fail(
                "Forbidden",
                "Only Admin users can view the audit log.",
                403);
        }

        var result = await store.SearchAuditRecordsAsync(filter, ct);
        return OperationResult<PagedResult<AuditRecord>>.Ok(result);
    }
}
