using Microsoft.AspNetCore.Mvc;

namespace PayLink.Api.BillerIntegration.Reconciliation;

/// <summary>The reconciliation report for support (FR-26). Admin and support only: add authorization when Accounts is in place.</summary>
[ApiController]
[Route("api/admin/reconciliation")]
public sealed class ReconciliationController(
    ReconciliationService reconciliation,
    IReconciliationStore store,
    TimeProvider clock) : ControllerBase
{
    /// <summary>The report of a day (default: yesterday, UTC). 404 if that day was not reconciled.</summary>
    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] DateOnly? date, CancellationToken ct)
    {
        var day = date ?? Yesterday();
        var report = await store.GetAsync(day, ct);
        return report is null
            ? NotFound(new { errorCode = "NO_REPORT", message = $"No reconciliation has run for {day:yyyy-MM-dd}." })
            : Ok(Present(report));
    }

    /// <summary>Runs (or re-runs) the reconciliation of a day now.</summary>
    [HttpPost("run")]
    public async Task<IActionResult> Run([FromQuery] DateOnly? date, CancellationToken ct) =>
        Ok(Present(await reconciliation.RunAsync(date ?? Yesterday(), ct)));

    /// <summary>Support marks a difference as reviewed.</summary>
    [HttpPost("items/{id:guid}/review")]
    public async Task<IActionResult> Review(Guid id, [FromBody] ReviewRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Reviewer))
            return BadRequest(new { errorCode = "INVALID_REQUEST", message = "reviewer is required." });

        return await store.MarkReviewedAsync(id, request.Reviewer, clock.GetUtcNow(), ct)
            ? NoContent()
            : NotFound(new { errorCode = "NOT_FOUND", message = "No reconciliation item has this id." });
    }

    public sealed record ReviewRequest(string Reviewer);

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
