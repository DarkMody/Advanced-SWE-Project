using System.Globalization;
using System.Net;
using System.Text;
using PayLink.Api.BillerIntegration.Configuration;
using PayLink.Api.BillerIntegration.Contracts;

namespace PayLink.Api.BillerIntegration.Adapters.AquaCo;

/// <summary>
/// AquaCo (water): SOAP-style XML over HTTP, slow (2 to 4 s), its own field names and numeric result codes.
/// AquaCo answers business results with HTTP 200 and a ResultCode: 0 is success, anything else means it did not pay.
/// </summary>
public sealed class AquaCoAdapter(IHttpClientFactory httpClientFactory, IBillerRegistry registry) : IBillerAdapter
{
    public const string Code = "AQUACO";

    private const string Ok = "0";
    private const string SubscriberNotFound = "1001";
    private const string TransactionNotFound = "1004";
    private const string DuplicateTransaction = "2002";

    public string BillerCode => Code;

    public async Task<BillInquiryResult> InquireAsync(BillInquiryRequest request, CancellationToken ct)
    {
        if (!request.Fields.TryGetValue(BillerFieldNames.SubscriberNumber, out var subscriber) || string.IsNullOrWhiteSpace(subscriber))
            return BillInquiryResult.Rejected("MISSING_FIELD", $"{BillerFieldNames.SubscriberNumber} is required.");

        var (status, reply) = await SendAsync(AquaCoSoap.Request("InquireBillRequest", ("SubscriberNo", subscriber)), ct);

        if (status == HttpStatusCode.ServiceUnavailable)
            return BillInquiryResult.Unavailable("BILLER_UNAVAILABLE", "AquaCo is unavailable.");

        if (reply is null || reply.IsFault)
            return BillInquiryResult.Unavailable("INVALID_RESPONSE", reply?["faultstring"] ?? "AquaCo sent an unreadable answer.");

        if (reply.ResultCode == Ok)
        {
            return decimal.TryParse(reply["BillAmount"], NumberStyles.Number, CultureInfo.InvariantCulture, out var amount)
                ? BillInquiryResult.Found(amount, reply["SubscriberName"] ?? "", reply["BillNo"])
                : BillInquiryResult.Unavailable("INVALID_RESPONSE", "AquaCo sent a bill without a valid amount.");
        }

        return reply.ResultCode switch
        {
            SubscriberNotFound => BillInquiryResult.NotFound(reply.ResultCode, reply.ResultMessage),
            _ when reply.ResultCode.StartsWith('3') => BillInquiryResult.Unavailable(reply.ResultCode, reply.ResultMessage), // service errors
            _ => BillInquiryResult.Rejected(reply.ResultCode, reply.ResultMessage)
        };
    }

    public async Task<BillerPaymentResult> PayAsync(BillerPaymentRequest request, CancellationToken ct)
    {
        if (!request.Fields.TryGetValue(BillerFieldNames.SubscriberNumber, out var subscriber) || string.IsNullOrWhiteSpace(subscriber))
            return BillerPaymentResult.Refused("MISSING_FIELD", $"{BillerFieldNames.SubscriberNumber} is required.");

        var xml = AquaCoSoap.Request("SubmitPaymentRequest",
            ("TransactionId", request.Reference),
            ("SubscriberNo", subscriber),
            ("PaidAmount", request.Amount.ToString("F2", CultureInfo.InvariantCulture)));

        var (status, reply) = await SendAsync(xml, ct);

        if (status == HttpStatusCode.ServiceUnavailable)
            return BillerPaymentResult.NotReached("BILLER_UNAVAILABLE", "AquaCo is unavailable.");

        if (status == HttpStatusCode.BadRequest && reply is { IsFault: true })
            return BillerPaymentResult.Refused("INVALID_REQUEST", reply["faultstring"]); // AquaCo rejected the message itself: not processed

        if (reply is null || reply.IsFault || status != HttpStatusCode.OK)
            return BillerPaymentResult.Unknown(status == HttpStatusCode.OK ? "INVALID_RESPONSE" : $"HTTP_{(int)status}", "AquaCo's answer could not be understood.");

        if (reply.ResultCode == Ok)
        {
            return string.IsNullOrWhiteSpace(reply["ReceiptNo"])
                ? BillerPaymentResult.Unknown("INVALID_RESPONSE", "AquaCo confirmed without a receipt number.") // paid but untrustworthy
                : BillerPaymentResult.Confirmed(reply["ReceiptNo"]);
        }

        // The same TransactionId with different data is a PayLink bug: we cannot tell what AquaCo did, so do not guess.
        if (reply.ResultCode == DuplicateTransaction)
            return BillerPaymentResult.Unknown(reply.ResultCode, reply.ResultMessage);

        // Any other code is AquaCo refusing with its own error code (hard case #3).
        return BillerPaymentResult.Refused(reply.ResultCode, reply.ResultMessage);
    }

    public async Task<BillerPaymentResult> QueryStatusAsync(string reference, CancellationToken ct)
    {
        var (_, reply) = await SendAsync(AquaCoSoap.Request("GetPaymentStatusRequest", ("TransactionId", reference)), ct);

        if (reply is { IsFault: false, ResultCode: Ok } && reply["PaymentState"] == "PAID" && !string.IsNullOrWhiteSpace(reply["ReceiptNo"]))
            return BillerPaymentResult.Confirmed(reply["ReceiptNo"]);

        if (reply is { IsFault: false } && reply.ResultCode == TransactionNotFound)
            return BillerPaymentResult.NotFound(reply.ResultCode, reply.ResultMessage);

        // Could not get a usable answer: the payment stays Unknown and is asked about again.
        return BillerPaymentResult.Unknown(reply?.ResultCode is { Length: > 0 } code ? code : "NO_ANSWER", "AquaCo could not answer the status query.");
    }

    private async Task<(HttpStatusCode Status, AquaCoReply? Reply)> SendAsync(string xml, CancellationToken ct)
    {
        var client = httpClientFactory.CreateClient("biller-" + Code); // one client (and connection pool) per biller
        using var content = new StringContent(xml, Encoding.UTF8, "text/xml");
        using var response = await client.PostAsync(new Uri(registry.Get(Code).BaseUrl, "soap/water"), content, ct);

        var body = await response.Content.ReadAsStringAsync(ct);
        return (response.StatusCode, AquaCoSoap.Parse(body));
    }
}
