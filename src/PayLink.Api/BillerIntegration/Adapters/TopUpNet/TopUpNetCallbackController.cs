using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using PayLink.Api.BillerIntegration.Callbacks;
using PayLink.Api.BillerIntegration.Contracts;

namespace PayLink.Api.BillerIntegration.Adapters.TopUpNet;

/// <summary>
/// The URL TopUpNet calls with the final result of a top-up (FR-14). It only translates TopUpNet's payload;
/// the rules (complete once, ignore duplicates, log) are in <see cref="BillerCallbackService"/>.
/// <list type="bullet">
/// <item><description>200: applied, or a duplicate that was ignored (the biller must stop retrying).</description></item>
/// <item><description>404: unknown payment reference (rejected and logged).</description></item>
/// <item><description>400: unreadable payload.</description></item>
/// </list>
/// </summary>
[ApiController]
[Route("api/callbacks/topupnet")]
public sealed class TopUpNetCallbackController(BillerCallbackService callbacks) : ControllerBase
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [HttpPost]
    public async Task<IActionResult> Receive([FromBody] TopUpNetCallbackWire callback, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(callback.Reference) || string.IsNullOrWhiteSpace(callback.TopUpNetReference))
            return BadRequest(new { errorCode = "INVALID_CALLBACK", message = "reference and topUpNetReference are required." });

        BillerPaymentResult result;
        switch (callback.Status)
        {
            case "SUCCESS":
                result = BillerPaymentResult.Confirmed(callback.TopUpNetReference);
                break;
            case "FAILED":
                result = BillerPaymentResult.Refused(callback.Reason ?? "FAILED", $"TopUpNet reported the top-up as failed ({callback.Reason}).");
                break;
            default:
                return BadRequest(new { errorCode = "INVALID_CALLBACK", message = "status must be SUCCESS or FAILED." });
        }

        var disposition = await callbacks.ProcessAsync(
            TopUpNetAdapter.Code, callback.Reference, callback.TopUpNetReference, result, JsonSerializer.Serialize(callback, Json), ct);

        return disposition switch
        {
            CallbackDisposition.Applied => Ok(new { status = "applied" }),
            CallbackDisposition.Duplicate => Ok(new { status = "duplicate_ignored" }),
            _ => NotFound(new { errorCode = "UNKNOWN_REFERENCE", message = "No payment has this reference." })
        };
    }
}
