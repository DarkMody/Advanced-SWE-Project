using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ElectroCo.Mock.Dtos;
using ElectroCo.Mock.Models;
using ElectroCo.Mock.Services;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;

namespace ElectroCo.Mock.Controllers;

/// <summary>
/// ElectroCo API v2 (the Phase 2 change): new field names, amounts in piasters, every request signed.
/// It shares the data (bills, recorded payments) and the mode/delay settings with v1.
/// </summary>
[ApiController]
[Route("api/v2")]
public sealed class ElectroCoV2Controller(
    MockStore store,
    MockBehavior behavior,
    RequestSigner signer,
    TimeProvider clock) : ControllerBase
{
    private static readonly Regex MeterPattern = new(@"^\d{8}$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [HttpGet("meters/{meterNo}/bill")]
    public Task<IActionResult> Bill(string meterNo, CancellationToken ct) =>
        behavior.ExecuteAsync(isPayment: false, () => Signed("", () => BillCore(meterNo)), ct);

    [HttpPost("transactions")]
    public async Task<IActionResult> Pay(CancellationToken ct)
    {
        var body = await ReadBodyAsync(ct);
        return await behavior.ExecuteAsync(isPayment: true, () => Signed(body, () => PayCore(body)), ct);
    }

    [HttpGet("transactions/{clientRef}")]
    public Task<IActionResult> Status(string clientRef, CancellationToken ct) =>
        behavior.ExecuteAsync(isPayment: false, () => Signed("", () => StatusCore(clientRef)), ct);

    /// <summary>Settlement file: signed like every request, but a batch artefact (no mode or delay).</summary>
    [HttpGet("settlement")]
    public IActionResult Settlement([FromQuery] string? date) => Signed("", () =>
    {
        DateOnly day;
        if (string.IsNullOrWhiteSpace(date))
            day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        else if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
            return Error(400, "INVALID_REQUEST", "date must be yyyy-MM-dd.");

        var csv = new StringBuilder("client_ref,tx_id,meter_no,amount_piasters,processed_at\n");
        foreach (var p in store.GetPaymentsForDate(day))
        {
            csv.Append(p.Reference).Append(',').Append(p.ElectroCoReference).Append(',').Append(p.MeterNumber).Append(',')
               .Append(ToPiasters(p.Amount).ToString(CultureInfo.InvariantCulture)).Append(',')
               .Append(p.PaidAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)).Append('\n');
        }

        return Content(csv.ToString(), "text/csv");
    });

    private IActionResult BillCore(string meterNo)
    {
        if (!MeterPattern.IsMatch(meterNo))
            return Error(400, "INVALID_METER", "meter_no must be exactly 8 digits.");

        var bill = store.FindBill(meterNo);
        return bill is null
            ? Error(404, "METER_UNKNOWN", $"No meter {meterNo}.")
            : Ok(new V2BillResponse(bill.MeterNumber, bill.CustomerName, ToPiasters(bill.AmountDue), "EGP", bill.BillId));
    }

    private IActionResult PayCore(string body)
    {
        V2PaymentRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<V2PaymentRequest>(body, Json);
        }
        catch (JsonException)
        {
            return Error(400, "INVALID_REQUEST", "The body is not valid JSON.");
        }

        if (request is null || string.IsNullOrWhiteSpace(request.ClientRef))
            return Error(400, "INVALID_REQUEST", "client_ref is required.");
        if (request.MeterNo is null || !MeterPattern.IsMatch(request.MeterNo))
            return Error(400, "INVALID_METER", "meter_no must be exactly 8 digits.");
        if (request.AmountPiasters is null)
            return Error(400, "INVALID_REQUEST", "amount_piasters is required.");

        var piasters = request.AmountPiasters.Value;
        if (piasters <= 0)
            return Ok(Declined("INVALID_AMOUNT", "amount_piasters must be greater than 0."));
        if (store.FindBill(request.MeterNo) is null)
            return Ok(Declined("METER_UNKNOWN", $"No meter {request.MeterNo}."));

        var amount = piasters / 100m;
        var result = store.RecordPayment(request.ClientRef, request.MeterNo, amount);
        if (!result.Created && (result.Payment.MeterNumber != request.MeterNo || result.Payment.Amount != amount))
            return Error(409, "REFERENCE_CONFLICT", "This client_ref was already used with a different meter or amount.");

        return Ok(Success(result.Payment));
    }

    private IActionResult StatusCore(string clientRef)
    {
        var payment = store.FindPayment(clientRef);
        return payment is null
            ? Error(404, "TX_UNKNOWN", $"No transaction with client_ref {clientRef}.")
            : Ok(Success(payment));
    }

    /// <summary>Runs <paramref name="core"/> only if the request is correctly signed.</summary>
    private IActionResult Signed(string body, Func<IActionResult> core)
    {
        var target = HttpContext.Features.Get<IHttpRequestFeature>()?.RawTarget;
        if (string.IsNullOrEmpty(target))
            target = Request.Path + Request.QueryString;

        var check = signer.Verify(Request.Method, target, body, Request.Headers["X-Timestamp"], Request.Headers["X-Signature"], clock.GetUtcNow());
        return check == SignatureCheck.Valid
            ? core()
            : Error(401, "INVALID_SIGNATURE", $"Request signature rejected ({check}).");
    }

    private async Task<string> ReadBodyAsync(CancellationToken ct)
    {
        using var reader = new StreamReader(Request.Body, Encoding.UTF8);
        return await reader.ReadToEndAsync(ct);
    }

    private static V2PaymentResponse Success(RecordedPayment p) => new("SUCCESS", p.ElectroCoReference, p.PaidAt, null, null);

    private static V2PaymentResponse Declined(string code, string reason) => new("DECLINED", null, null, code, reason);

    private static long ToPiasters(decimal egp) => (long)decimal.Round(egp * 100m, 0, MidpointRounding.AwayFromZero);

    private static IActionResult Error(int status, string code, string message) =>
        new ObjectResult(new V2Error(code, message)) { StatusCode = status };
}