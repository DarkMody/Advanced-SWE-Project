using System.Net;
using System.Text;
using PayLink.Api.BillerIntegration.Adapters.AquaCo;
using PayLink.Api.BillerIntegration.Contracts;

namespace PayLink.Tests.BillerIntegration;

public class AquaCoAdapterTests
{
    private static readonly IReadOnlyDictionary<string, string> Subscriber = new Dictionary<string, string> { [BillerFieldNames.SubscriberNumber] = "7001001" };

    private static HttpResponseMessage Soap(HttpStatusCode status, string body) => new(status)
    {
        Content = new StringContent(
            $"""<?xml version="1.0" encoding="utf-8"?><soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/"><soap:Body>{body}</soap:Body></soap:Envelope>""",
            Encoding.UTF8, "text/xml")
    };

    private static HttpResponseMessage Reply(string operation, string fields, HttpStatusCode status = HttpStatusCode.OK) =>
        Soap(status, $"""<{operation}Response xmlns="http://aquaco.example/water">{fields}</{operation}Response>""");

    private static (AquaCoAdapter Adapter, StubHandler Handler) Create(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new StubHandler(respond);
        return (new AquaCoAdapter(new StubHttpClientFactory(handler), TestRegistry.With(10, "AQUACO")), handler);
    }

    private static BillerPaymentRequest Payment(decimal amount = 100m, IReadOnlyDictionary<string, string>? fields = null) =>
        new("PL-1", "AQUACO", amount, fields ?? Subscriber);

    private const string PaidOk = "<ResultCode>0</ResultCode><ResultMessage>OK</ResultMessage><TransactionId>PL-1</TransactionId><ReceiptNo>AQ-R-1</ReceiptNo>";

    // ---------- inquiry ----------

    [Fact]
    public async Task Inquire_Found_MapsTheBill_AndSendsAnXmlRequestToTheSoapUrl()
    {
        var (adapter, handler) = Create(_ => Reply("InquireBill",
            "<ResultCode>0</ResultCode><ResultMessage>OK</ResultMessage><SubscriberNo>7001001</SubscriberNo><SubscriberName>Hoda Fathy</SubscriberName><BillAmount>180.75</BillAmount><BillNo>W-1</BillNo>"));

        var result = await adapter.InquireAsync(new BillInquiryRequest("AQUACO", Subscriber), CancellationToken.None);

        Assert.Equal(InquiryStatus.Found, result.Status);
        Assert.Equal(180.75m, result.AmountDue);
        Assert.Equal("Hoda Fathy", result.CustomerName);
        Assert.Equal("W-1", result.BillReference);

        var request = handler.Requests.Single();
        Assert.Equal("http://aquaco.test/soap/water", request.Url);
        Assert.Contains("<InquireBillRequest", request.Body);
        Assert.Contains(">7001001</SubscriberNo>", request.Body);
    }

    [Theory]
    [InlineData("1001", InquiryStatus.NotFound)]
    [InlineData("1002", InquiryStatus.Rejected)]
    [InlineData("3001", InquiryStatus.Unavailable)]
    [InlineData("3055", InquiryStatus.Unavailable)]
    public async Task Inquire_ResultCodes_AreMapped(string code, InquiryStatus expected)
    {
        var (adapter, _) = Create(_ => Reply("InquireBill", $"<ResultCode>{code}</ResultCode><ResultMessage>m</ResultMessage>"));

        var result = await adapter.InquireAsync(new BillInquiryRequest("AQUACO", Subscriber), CancellationToken.None);

        Assert.Equal(expected, result.Status);
        Assert.Equal(code, result.ErrorCode);
    }

    [Fact]
    public async Task Inquire_MissingField_IsRejected_WithoutCallingTheBiller()
    {
        var (adapter, handler) = Create(_ => Reply("InquireBill", "<ResultCode>0</ResultCode>"));

        var result = await adapter.InquireAsync(new BillInquiryRequest("AQUACO", new Dictionary<string, string>()), CancellationToken.None);

        Assert.Equal(InquiryStatus.Rejected, result.Status);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, "<soap:Fault><faultcode>soap:Server</faultcode><faultstring>down</faultstring></soap:Fault>")]
    [InlineData(HttpStatusCode.InternalServerError, "<soap:Fault><faultcode>soap:Server</faultcode><faultstring>boom</faultstring></soap:Fault>")]
    public async Task Inquire_Outage_IsUnavailable(HttpStatusCode status, string body)
    {
        var (adapter, _) = Create(_ => Soap(status, body));

        Assert.Equal(InquiryStatus.Unavailable, (await adapter.InquireAsync(new BillInquiryRequest("AQUACO", Subscriber), CancellationToken.None)).Status);
    }

    [Fact]
    public async Task Inquire_UnreadableAnswer_IsUnavailable()
    {
        var (adapter, _) = Create(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("not xml at all") });

        Assert.Equal(InquiryStatus.Unavailable, (await adapter.InquireAsync(new BillInquiryRequest("AQUACO", Subscriber), CancellationToken.None)).Status);
    }

    // ---------- payment ----------

    [Fact]
    public async Task Pay_Success_IsConfirmed_WithTheReceiptNo_AndSendsAquaCoFieldNames()
    {
        var (adapter, handler) = Create(_ => Reply("SubmitPayment", PaidOk));

        var result = await adapter.PayAsync(Payment(100m), CancellationToken.None);

        Assert.Equal(BillerOutcome.Confirmed, result.Outcome);
        Assert.Equal("AQ-R-1", result.BillerReference);

        var body = handler.Requests.Single().Body;
        Assert.Contains("<SubmitPaymentRequest", body);
        Assert.Contains(">PL-1</TransactionId>", body);
        Assert.Contains(">7001001</SubscriberNo>", body);
        Assert.Contains(">100.00</PaidAmount>", body); // two decimals, invariant culture
    }

    [Theory]
    [InlineData("2001")] // above the bill amount
    [InlineData("1001")] // subscriber not found
    [InlineData("1003")] // invalid amount
    [InlineData("3001")] // service error
    [InlineData("3055")] // any other AquaCo code
    public async Task Pay_AnyOtherResultCode_IsRefused_WithAquaCosReason(string code)
    {
        var (adapter, _) = Create(_ => Reply("SubmitPayment", $"<ResultCode>{code}</ResultCode><ResultMessage>AquaCo says no</ResultMessage>"));

        var result = await adapter.PayAsync(Payment(), CancellationToken.None);

        Assert.Equal(BillerOutcome.Refused, result.Outcome);
        Assert.Equal(code, result.ErrorCode);
        Assert.Equal("AquaCo says no", result.Message);
    }

    [Fact]
    public async Task Pay_DuplicateTransactionWithDifferentData_IsUnknown_NotGuessed()
    {
        var (adapter, _) = Create(_ => Reply("SubmitPayment", "<ResultCode>2002</ResultCode><ResultMessage>dup</ResultMessage>"));

        Assert.Equal(BillerOutcome.Unknown, (await adapter.PayAsync(Payment(), CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task Pay_MissingField_IsRefused_WithoutCallingTheBiller()
    {
        var (adapter, handler) = Create(_ => Reply("SubmitPayment", PaidOk));

        var result = await adapter.PayAsync(Payment(fields: new Dictionary<string, string>()), CancellationToken.None);

        Assert.Equal(BillerOutcome.Refused, result.Outcome);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Pay_ServiceUnavailable_IsNotReached()
    {
        var (adapter, _) = Create(_ => Soap(HttpStatusCode.ServiceUnavailable, "<soap:Fault><faultcode>soap:Server</faultcode><faultstring>down</faultstring></soap:Fault>"));

        Assert.Equal(BillerOutcome.NotReached, (await adapter.PayAsync(Payment(), CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task Pay_MalformedMessageFault_IsRefused_BecauseAquaCoRejectedTheMessageItself()
    {
        var (adapter, _) = Create(_ => Soap(HttpStatusCode.BadRequest, "<soap:Fault><faultcode>soap:Client</faultcode><faultstring>bad xml</faultstring></soap:Fault>"));

        var result = await adapter.PayAsync(Payment(), CancellationToken.None);

        Assert.Equal(BillerOutcome.Refused, result.Outcome);
        Assert.Equal("INVALID_REQUEST", result.ErrorCode);
    }

    [Fact]
    public async Task Pay_ServerError_IsUnknown()
    {
        var (adapter, _) = Create(_ => Soap(HttpStatusCode.InternalServerError, "<soap:Fault><faultcode>soap:Server</faultcode><faultstring>boom</faultstring></soap:Fault>"));

        Assert.Equal(BillerOutcome.Unknown, (await adapter.PayAsync(Payment(), CancellationToken.None)).Outcome);
    }

    [Theory]
    [InlineData("not xml at all")]
    [InlineData("<?xml version=\"1.0\"?><Something/>")]
    public async Task Pay_UnreadableAnswer_IsUnknown(string body)
    {
        var (adapter, _) = Create(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });

        Assert.Equal(BillerOutcome.Unknown, (await adapter.PayAsync(Payment(), CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task Pay_SuccessWithoutAReceipt_IsUnknown_BecauseItIsNotTrustworthy()
    {
        var (adapter, _) = Create(_ => Reply("SubmitPayment", "<ResultCode>0</ResultCode><ResultMessage>OK</ResultMessage>"));

        Assert.Equal(BillerOutcome.Unknown, (await adapter.PayAsync(Payment(), CancellationToken.None)).Outcome);
    }

    // ---------- status query ----------

    [Fact]
    public async Task QueryStatus_Paid_IsConfirmed()
    {
        var (adapter, handler) = Create(_ => Reply("GetPaymentStatus", "<ResultCode>0</ResultCode><TransactionId>PL-1</TransactionId><ReceiptNo>AQ-R-1</ReceiptNo><PaymentState>PAID</PaymentState>"));

        var result = await adapter.QueryStatusAsync("PL-1", CancellationToken.None);

        Assert.Equal(BillerOutcome.Confirmed, result.Outcome);
        Assert.Equal("AQ-R-1", result.BillerReference);
        Assert.Contains("<GetPaymentStatusRequest", handler.Requests.Single().Body);
    }

    [Fact]
    public async Task QueryStatus_TransactionNotFound_IsNotFound()
    {
        var (adapter, _) = Create(_ => Reply("GetPaymentStatus", "<ResultCode>1004</ResultCode><ResultMessage>no</ResultMessage>"));

        Assert.Equal(BillerOutcome.NotFound, (await adapter.QueryStatusAsync("PL-1", CancellationToken.None)).Outcome);
    }

    [Theory]
    [InlineData("3001")]
    [InlineData("1002")]
    public async Task QueryStatus_AnyOtherCode_IsUnknown(string code)
    {
        var (adapter, _) = Create(_ => Reply("GetPaymentStatus", $"<ResultCode>{code}</ResultCode>"));

        Assert.Equal(BillerOutcome.Unknown, (await adapter.QueryStatusAsync("PL-1", CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task QueryStatus_Outage_IsUnknown()
    {
        var (adapter, _) = Create(_ => Soap(HttpStatusCode.ServiceUnavailable, "<soap:Fault><faultcode>soap:Server</faultcode><faultstring>down</faultstring></soap:Fault>"));

        Assert.Equal(BillerOutcome.Unknown, (await adapter.QueryStatusAsync("PL-1", CancellationToken.None)).Outcome);
    }
}
