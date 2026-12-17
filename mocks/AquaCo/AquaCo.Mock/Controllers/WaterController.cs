using System.Globalization;
using System.Text;
using System.Xml.Linq;
using AquaCo.Mock.Models;
using AquaCo.Mock.Services;
using AquaCo.Mock.Soap;
using Microsoft.AspNetCore.Mvc;

namespace AquaCo.Mock.Controllers;

/// <summary>
/// The SOAP-style endpoint. One URL, the operation is the first element inside soap:Body:
/// InquireBillRequest, SubmitPaymentRequest, GetPaymentStatusRequest.
/// </summary>
[ApiController]
[Route("soap/water")]
public sealed class WaterController(AquaService service, AquaBehavior behavior) : ControllerBase
{
    private const string InquireBill = "InquireBillRequest";
    private const string SubmitPayment = "SubmitPaymentRequest";
    private const string GetPaymentStatus = "GetPaymentStatusRequest";

    [HttpPost]
    [Consumes("text/xml", "application/xml")]
    public async Task<IActionResult> Post(CancellationToken ct)
    {
        using var reader = new StreamReader(Request.Body, Encoding.UTF8);
        var xml = await reader.ReadToEndAsync(ct);

        if (!SoapEnvelope.TryParse(xml, out var operation, out var error))
            return Xml(SoapEnvelope.Fault("soap:Client", error), StatusCodes.Status400BadRequest);

        var name = operation.Name.LocalName;
        if (name is not (InquireBill or SubmitPayment or GetPaymentStatus))
            return Xml(SoapEnvelope.Fault("soap:Client", $"Unknown operation '{name}'."), StatusCodes.Status400BadRequest);

        var responseName = name[..^"Request".Length] + "Response";

        return await behavior.ExecuteAsync(
            isPayment: name == SubmitPayment,
            action: () => Dispatch(name, responseName, operation),
            failResult: s => Xml(SoapEnvelope.Response(responseName,
                ("ResultCode", s.ErrorCode),
                ("ResultMessage", "AquaCo refused the request (mock mode FAIL)."))),
            downResult: () => Xml(
                SoapEnvelope.Fault("soap:Server", "AquaCo is unavailable (mock mode DOWN)."),
                StatusCodes.Status503ServiceUnavailable),
            ct);
    }

    private IActionResult Dispatch(string name, string responseName, XElement operation)
    {
        switch (name)
        {
            case InquireBill:
            {
                var r = service.Inquire(SoapEnvelope.Field(operation, "SubscriberNo"));
                return Xml(SoapEnvelope.Response(responseName,
                    ("ResultCode", r.Code),
                    ("ResultMessage", r.Message),
                    ("SubscriberNo", r.Bill?.SubscriberNo),
                    ("SubscriberName", r.Bill?.SubscriberName),
                    ("BillAmount", r.Bill is null ? null : Money(r.Bill.BillAmount)),
                    ("BillNo", r.Bill?.BillNo)));
            }

            case SubmitPayment:
            {
                var r = service.Pay(
                    SoapEnvelope.Field(operation, "TransactionId"),
                    SoapEnvelope.Field(operation, "SubscriberNo"),
                    SoapEnvelope.Field(operation, "PaidAmount"));
                return Xml(SoapEnvelope.Response(responseName,
                    ("ResultCode", r.Code),
                    ("ResultMessage", r.Message),
                    ("TransactionId", r.Payment?.TransactionId),
                    ("ReceiptNo", r.Payment?.ReceiptNo),
                    ("PaymentDate", r.Payment is null ? null : Timestamp(r.Payment.PaidAt))));
            }

            default: // GetPaymentStatusRequest
            {
                var r = service.Status(SoapEnvelope.Field(operation, "TransactionId"));
                return Xml(SoapEnvelope.Response(responseName,
                    ("ResultCode", r.Code),
                    ("ResultMessage", r.Message),
                    ("TransactionId", r.Payment?.TransactionId),
                    ("ReceiptNo", r.Payment?.ReceiptNo),
                    ("PaymentState", r.Payment is null ? null : "PAID"),
                    ("PaymentDate", r.Payment is null ? null : Timestamp(r.Payment.PaidAt))));
            }
        }
    }

    private static IActionResult Xml(string xml, int statusCode = StatusCodes.Status200OK) =>
        new ContentResult { Content = xml, ContentType = "text/xml; charset=utf-8", StatusCode = statusCode };

    private static string Money(decimal value) => value.ToString("F2", CultureInfo.InvariantCulture);

    private static string Timestamp(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
}
