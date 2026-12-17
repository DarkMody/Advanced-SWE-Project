using PayLink.Api.Endpoints;
using PayLink.Api.Persistence;

namespace PayLink.Api.Modules.Audit;

public static class AuditEndpoints
{
    public static void MapAuditEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/admin/audit-logs", async (
            HttpContext http,
            IPayLinkStore store,
            IAuditService auditService,
            string? entityId = null,
            string? paymentReference = null,
            Guid? actorUserId = null,
            string? action = null,
            DateTime? fromUtc = null,
            DateTime? toUtc = null,
            int page = 1,
            int pageSize = 50,
            CancellationToken ct = default) =>
        {
            var actor = await EndpointHelpers.ResolveActorAsync(http, store);
            var filter = new AuditSearchFilter(entityId, paymentReference, actorUserId, action, fromUtc, toUtc, page, pageSize);
            return EndpointHelpers.ToHttpResult(await auditService.SearchAsync(actor, filter, ct));
        })
        .WithTags("Audit Log")
        .WithSummary("Search immutable audit records by account/entity, payment reference, actor, action, and date range (Admin)")
        .Produces<PagedResult<AuditRecord>>(200)
        .Produces<ApiErrorResponse>(403);
    }
}
