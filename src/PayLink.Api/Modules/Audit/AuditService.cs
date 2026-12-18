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

    public async Task<OperationResult<DailyTotalsReport>> GetDailyTotalsAsync(
        RequestActor actor,
        DateOnly? cairoDate = null,
        CancellationToken ct = default)
    {
        var cairoTz = ResolveCairoTimeZone();
        var targetDate = cairoDate ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, cairoTz));

        var auth = await AuthorizationHelper.RequireRoleAsync(
            actor,
            this,
            "ViewDailyTotals",
            "DailyTotalsReport",
            targetDate.ToString("yyyy-MM-dd"),
            ct,
            "Admin");
        if (!auth.IsSuccess)
        {
            return OperationResult<DailyTotalsReport>.Fail(auth.ErrorCode!, auth.ErrorMessage!, auth.HttpStatus);
        }

        var localStart = DateTime.SpecifyKind(targetDate.ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        var localEnd = DateTime.SpecifyKind(targetDate.AddDays(1).ToDateTime(TimeOnly.MinValue), DateTimeKind.Unspecified);
        var windowStartUtc = TimeZoneInfo.ConvertTimeToUtc(localStart, cairoTz);
        var windowEndUtc = TimeZoneInfo.ConvertTimeToUtc(localEnd, cairoTz);

        var report = await store.GetDailyTotalsAsync(targetDate, windowStartUtc, windowEndUtc, ct);
        return OperationResult<DailyTotalsReport>.Ok(report);
    }

    private static TimeZoneInfo ResolveCairoTimeZone()
    {
        if (TimeZoneInfo.TryFindSystemTimeZoneById("Africa/Cairo", out var iana))
        {
            return iana;
        }
        if (TimeZoneInfo.TryFindSystemTimeZoneById("Egypt Standard Time", out var win))
        {
            return win;
        }
        return TimeZoneInfo.CreateCustomTimeZone("Africa/Cairo", TimeSpan.FromHours(2), "Cairo", "Cairo");
    }
}
