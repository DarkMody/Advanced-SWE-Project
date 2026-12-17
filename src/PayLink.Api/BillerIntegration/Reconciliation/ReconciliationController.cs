using Microsoft.AspNetCore.Mvc;
using PayLink.Api.Endpoints;
using PayLink.Api.Modules.AccountsAndWallet;
using PayLink.Api.Modules.Audit;
using PayLink.Api.Persistence;
using PayLink.Api.Shared;

namespace PayLink.Api.BillerIntegration.Reconciliation;

/// <summary>Support can view/review reconciliation differences; only Admin can trigger a reconciliation run.</summary>
[ApiController]
[Route("api/admin/reconciliation")]
public sealed class ReconciliationController(
    ReconciliationService reconciliation,
    IReconciliationStore store,
    TimeProvider clock,
    IPayLinkStore accounts,
    IAuditService audit,
    ReconciliationOptions? options = null,
    IReconciliationRequestPublisher? publisher = null) : ControllerBase
{
    /// <summary>The report of a day (default: yesterday, UTC). Support and Admin only.</summary>
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] DateOnly? date, CancellationToken ct)
    {
        var (user, actor) = await ResolveActorAsync(ct);
        var authorization = await AuthorizationHelper.RequireRoleAsync(
            actor, audit, "ViewReconciliationReport", "ReconciliationReport", (date ?? Yesterday()).ToString("yyyy-MM-dd"), ct,
            "Support", "Admin");
        if (!authorization.IsSuccess)
            return StatusCode(authorization.HttpStatus, new { errorCode = authorization.ErrorCode, message = authorization.ErrorMessage });

        var day = date ?? Yesterday();
        var report = await store.GetAsync(day, ct);
        return report is null
            ? NotFound(new { errorCode = "NO_REPORT", message = $"No reconciliation has run for {day:yyyy-MM-dd}." })
            : Ok(Present(report));
    }

    /// <summary>Runs (or re-runs) a day's reconciliation. Admin only.</summary>
    [HttpPost("run")]
    public async Task<IActionResult> Run([FromQuery] DateOnly? date, CancellationToken ct)
    {
        var (user, actor) = await ResolveActorAsync(ct);
        var day = date ?? Yesterday();
        var authorization = await AuthorizationHelper.RequireRoleAsync(
            actor, audit, "RunReconciliation", "ReconciliationReport", day.ToString("yyyy-MM-dd"), ct, "Admin");
        if (!authorization.IsSuccess)
            return StatusCode(authorization.HttpStatus, new { errorCode = authorization.ErrorCode, message = authorization.ErrorMessage });

        if (options?.Mode == ReconciliationMode.Publisher && publisher is not null)
        {
            ReconciliationRequestedEvent request;
            try
            {
                request = await publisher.RequestAsync(day, user!.Id.ToString(), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return StatusCode(503, new { errorCode = "BROKER_UNAVAILABLE", message = "The reconciliation could not be requested right now. Try again." });
            }

            // The broker accepted the request. Audit failure must not turn a successfully queued request
            // into a 503 response that encourages the caller to enqueue a duplicate.
            await audit.RecordAsync(actor, "ReconciliationRunRequested", "ReconciliationReport", day.ToString("yyyy-MM-dd"),
                "Administrator requested reconciliation through the event broker.",
                newValue: new { requestId = request.RequestId, date = day }, ct: ct);
            return Accepted(new
            {
                requestId = request.RequestId,
                date = day.ToString("yyyy-MM-dd"),
                status = "QUEUED",
                message = "The reconciliation was requested. Read the report with GET /api/admin/reconciliation?date= when it is done."
            });
        }

        var report = await reconciliation.RunAsync(day, ct);
        await audit.RecordAsync(actor, "ReconciliationRunCompleted", "ReconciliationReport", day.ToString("yyyy-MM-dd"),
            "Administrator ran reconciliation.", newValue: new { report.Matched, report.AutoResolved, report.NeedsReview }, ct: ct);
        return Ok(Present(report));
    }

    /// <summary>Support or Admin marks a difference as reviewed; reviewer identity comes from the stored user account.</summary>
    [HttpPost("items/{id:guid}/review")]
    public async Task<IActionResult> Review(Guid id, [FromBody] ReviewRequest? request, CancellationToken ct)
    {
        var (user, actor) = await ResolveActorAsync(ct);
        var authorization = await AuthorizationHelper.RequireRoleAsync(
            actor, audit, "ReviewReconciliationItem", "ReconciliationItem", id.ToString(), ct, "Support", "Admin");
        if (!authorization.IsSuccess)
            return StatusCode(authorization.HttpStatus, new { errorCode = authorization.ErrorCode, message = authorization.ErrorMessage });

        var reason = string.IsNullOrWhiteSpace(request?.Reason) ? "Reviewed by support." : request!.Reason.Trim();
        var reviewedAt = clock.GetUtcNow();
        if (!await store.MarkReviewedAsync(id, user!.FullName, reviewedAt, ct))
            return NotFound(new { errorCode = "NOT_FOUND", message = "No reconciliation item has this id." });

        await audit.RecordAsync(actor, "ReconciliationItemReviewed", "ReconciliationItem", id.ToString(), reason,
            newValue: new { reviewedBy = user.FullName, reviewedAt }, ct: ct);
        return NoContent();
    }

    public sealed record ReviewRequest(string? Reason = null);

    private async Task<(User? User, RequestActor Actor)> ResolveActorAsync(CancellationToken ct)
    {
        // Shared resolver accepts verified claims, or the Development-only demo user ID; role always comes from storage.
        var actor = await EndpointHelpers.ResolveActorAsync(HttpContext, accounts);
        var user = actor.UserId is Guid userId
            ? await accounts.GetUserByIdAsync(userId, ct)
            : null;
        return (user, actor);
    }

    private DateOnly Yesterday() => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddDays(-1);

    private static object Present(ReconciliationReport report) => new
    {
        date = report.Date.ToString("yyyy-MM-dd"),
        generatedAt = report.GeneratedAt,
        summary = new { matched = report.Matched, autoResolved = report.AutoResolved, needsReview = report.NeedsReview, items = report.Items.Count },
        billers = report.Billers,
        items = report.Items.Select(i => new
        {
            i.Id,
            i.BillerCode,
            i.PaymentReference,
            i.BillerReference,
            i.SettlementAmount,
            i.PaylinkAmount,
            i.PaylinkStatus,
            i.Result,
            i.Resolution,
            i.NeedsReview,
            i.IsReviewed,
            i.ReviewedBy,
            i.ReviewedAt
        })
    };
}
