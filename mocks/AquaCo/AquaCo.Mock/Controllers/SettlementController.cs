using System.Globalization;
using System.Text;
using AquaCo.Mock.Services;
using Microsoft.AspNetCore.Mvc;

namespace AquaCo.Mock.Controllers;

/// <summary>The daily settlement file (CSV). A batch artefact: not affected by mode or delay.</summary>
[ApiController]
[Route("api/settlement")]
public sealed class SettlementController(AquaService service, TimeProvider clock) : ControllerBase
{
    [HttpGet]
    public IActionResult Get([FromQuery] string? date)
    {
        DateOnly day;
        if (string.IsNullOrWhiteSpace(date))
        {
            day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        }
        else if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
        {
            return BadRequest(new Dtos.ErrorResponse("INVALID_REQUEST", "date must be yyyy-MM-dd."));
        }

        var csv = new StringBuilder("transactionId,receiptNo,subscriberNo,amount,paidAt\n");
        foreach (var p in service.GetPaymentsForDate(day))
        {
            csv.Append(p.TransactionId).Append(',')
               .Append(p.ReceiptNo).Append(',')
               .Append(p.SubscriberNo).Append(',')
               .Append(p.Amount.ToString("F2", CultureInfo.InvariantCulture)).Append(',')
               .Append(p.PaidAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture))
               .Append('\n');
        }

        return Content(csv.ToString(), "text/csv");
    }
}
