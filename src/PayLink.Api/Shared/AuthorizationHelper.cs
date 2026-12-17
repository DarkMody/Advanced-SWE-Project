using PayLink.Api.Modules.Audit;

namespace PayLink.Api.Shared;

public static class AuthorizationHelper
{
    public static async Task<OperationResult<bool>> RequireRoleAsync(
        RequestActor actor,
        IAuditService auditService,
        string attemptedAction,
        string entityType,
        string entityId,
        CancellationToken ct,
        params string[] allowedRoles)
    {
        if (allowedRoles.Any(r => string.Equals(r, actor.Role, StringComparison.OrdinalIgnoreCase)))
        {
            return OperationResult<bool>.Ok(true);
        }

        await auditService.RecordAsync(
            actor,
            "AccessDenied",
            entityType,
            entityId,
            $"Unauthorized attempt to {attemptedAction} with role '{actor.Role}'. Required: {string.Join(", ", allowedRoles)}.",
            ct: ct);

        return OperationResult<bool>.Fail(
            "Forbidden",
            $"Role '{actor.Role}' is not authorized to perform '{attemptedAction}'.",
            403);
    }

    public static bool HasMoreThanTwoDecimalPlaces(decimal value) =>
        decimal.Round(value, 2, MidpointRounding.AwayFromZero) != value;
}
