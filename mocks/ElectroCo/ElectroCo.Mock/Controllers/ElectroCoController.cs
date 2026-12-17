using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ElectroCo.Mock.Dtos;
using ElectroCo.Mock.Models;
using ElectroCo.Mock.Services;
using Microsoft.AspNetCore.Mvc;
namespace ElectroCo.Mock.Controllers;
[ApiController]
[Route("api/v1")]
public sealed class ElectroCoController(MockStore store, MockBehavior behavior, TimeProvider clock) : ControllerBase
{
    private static readonly Regex MeterNumberPattern = new(@"^\d{8}$", RegexOptions.Compiled);
    [HttpGet("bills/{meterNumber}")] public Task<IActionResult> Inquiry(string meterNumber,CancellationToken ct) => behavior.ExecuteAsync(isPayment:false,()=>InquiryCore(meterNumber),ct);
    [HttpPost("payments")] public Task<IActionResult> Pay([FromBody] PaymentRequest request,CancellationToken ct) => behavior.ExecuteAsync(isPayment:true,()=>PayCore(request),ct);
    [HttpGet("payments/{reference}")] public Task<IActionResult> Status(string reference,CancellationToken ct) => behavior.ExecuteAsync(isPayment:false,()=>StatusCore(reference),ct);
    [HttpGet("settlement")] public IActionResult Settlement([FromQuery] string? date)
    {
        DateOnly day;
        if(string.IsNullOrWhiteSpace(date)) day=DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        else if(!DateOnly.TryParseExact(date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out day)) return ApiErrors.Error(400,ErrorCodes.InvalidRequest,"date must be yyyy-MM-dd.");
        var csv=new StringBuilder("reference,electroCoReference,meterNumber,amount,paidAt\n");
        foreach(var p in store.GetPaymentsForDate(day)) csv.Append(p.Reference).Append(',').Append(p.ElectroCoReference).Append(',').Append(p.MeterNumber).Append(',').Append(p.Amount.ToString("F2",CultureInfo.InvariantCulture)).Append(',').Append(p.PaidAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",CultureInfo.InvariantCulture)).Append('\n');
        return Content(csv.ToString(),"text/csv");
    }
    private IActionResult InquiryCore(string meterNumber)
    {
        if(!MeterNumberPattern.IsMatch(meterNumber)) return ApiErrors.Error(400,ErrorCodes.InvalidMeterNumber,"Meter number must be exactly 8 digits.");
        var bill=store.FindBill(meterNumber); if(bill is null) return ApiErrors.Error(404,ErrorCodes.MeterNotFound,$"No meter {meterNumber}.");
        return Ok(new BillInquiryResponse(bill.MeterNumber,bill.CustomerName,bill.AmountDue,"EGP",bill.BillId));
    }
    private IActionResult PayCore(PaymentRequest request)
    {
        if(string.IsNullOrWhiteSpace(request.Reference)) return ApiErrors.Error(400,ErrorCodes.InvalidRequest,"reference is required.");
        if(request.MeterNumber is null || !MeterNumberPattern.IsMatch(request.MeterNumber)) return ApiErrors.Error(400,ErrorCodes.InvalidMeterNumber,"Meter number must be exactly 8 digits.");
        if(request.Amount is null) return ApiErrors.Error(400,ErrorCodes.InvalidRequest,"amount is required.");
        var amount=request.Amount.Value;
        if(amount<=0 || decimal.Round(amount,2)!=amount) return Ok(PaymentResponse.Refused(ErrorCodes.InvalidAmount,"Amount must be greater than 0 with at most 2 decimals."));
        if(store.FindBill(request.MeterNumber) is null) return Ok(PaymentResponse.Refused(ErrorCodes.MeterNotFound,$"No meter {request.MeterNumber}."));
        var result=store.RecordPayment(request.Reference,request.MeterNumber,amount);
        if(!result.Created && (result.Payment.MeterNumber!=request.MeterNumber || result.Payment.Amount!=amount)) return ApiErrors.Error(409,ErrorCodes.ReferenceConflict,"This reference was already used with a different meter or amount.");
        return Ok(PaymentResponse.Paid(result.Payment));
    }
    private IActionResult StatusCore(string reference)
    {
        var payment=store.FindPayment(reference); return payment is null ? ApiErrors.Error(404,ErrorCodes.NotFound,$"No payment with reference {reference}.") : Ok(PaymentResponse.Paid(payment));
    }
}
