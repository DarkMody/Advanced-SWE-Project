using System.Net;
using PayLink.Api.BillerIntegration.Adapters.ElectroCo;
using PayLink.Api.BillerIntegration.Contracts;

namespace PayLink.Tests.BillerIntegration;

public class ElectroCoAdapterTests
{
    private static readonly IReadOnlyDictionary<string, string> Meter = new Dictionary<string, string> { [BillerFieldNames.MeterNumber] = "12345678" };

    private static (ElectroCoAdapter Adapter, StubHandler Handler) Create(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new StubHandler(respond);
        return (new ElectroCoAdapter(new StubHttpClientFactory(handler), TestRegistry.With(10, "ELECTROCO")), handler);
    }

    private static BillerPaymentRequest Payment(IReadOnlyDictionary<string, string>? fields = null) =>
        new("PL-1", "ELECTROCO", 350.00m, fields ?? Meter);

    // ---------- inquiry ----------

    [Fact]
    public async Task Inquire_Found_MapsTheBill_AndCallsTheRightUrl()
    {
        var (adapter, handler) = Create(_ => Http.Json(HttpStatusCode.OK,
            """{"meterNumber":"12345678","customerName":"Sara Ahmed","amountDue":350.00,"currency":"EGP","billId":"BILL-1"}"""));

        var result = await adapter.InquireAsync(new BillInquiryRequest("ELECTROCO", Meter), CancellationToken.None);

        Assert.Equal(InquiryStatus.Found, result.Status);
        Assert.Equal(350.00m, result.AmountDue);
        Assert.Equal("Sara Ahmed", result.CustomerName);
        Assert.Equal("BILL-1", result.BillReference);
        Assert.Equal("http://electroco.test/api/v1/bills/12345678", handler.Requests.Single().Url);
    }

    [Fact]
    public async Task Inquire_UnknownMeter_IsNotFound()
    {
        var (adapter, _) = Create(_ => Http.Json(HttpStatusCode.NotFound, """{"errorCode":"METER_NOT_FOUND","message":"No meter."}"""));

        var result = await adapter.InquireAsync(new BillInquiryRequest("ELECTROCO", Meter), CancellationToken.None);

        Assert.Equal(InquiryStatus.NotFound, result.Status);
        Assert.Equal("METER_NOT_FOUND", result.ErrorCode);
    }

    [Fact]
    public async Task Inquire_MissingField_IsRejected_WithoutCallingTheBiller()
    {
        var (adapter, handler) = Create(_ => Http.Json(HttpStatusCode.OK, "{}"));

        var result = await adapter.InquireAsync(new BillInquiryRequest("ELECTROCO", new Dictionary<string, string>()), CancellationToken.None);

        Assert.Equal(InquiryStatus.Rejected, result.Status);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Inquire_ServerErrors_AreUnavailable(HttpStatusCode status)
    {
        var (adapter, _) = Create(_ => Http.Json(status, """{"errorCode":"X","message":"x"}"""));

        var result = await adapter.InquireAsync(new BillInquiryRequest("ELECTROCO", Meter), CancellationToken.None);

        Assert.Equal(InquiryStatus.Unavailable, result.Status);
    }

    [Fact]
    public async Task Inquire_UnreadableBody_IsUnavailable()
    {
        var (adapter, _) = Create(_ => Http.Json(HttpStatusCode.OK, "<html>oops</html>"));

        Assert.Equal(InquiryStatus.Unavailable, (await adapter.InquireAsync(new BillInquiryRequest("ELECTROCO", Meter), CancellationToken.None)).Status);
    }

    // ---------- payment ----------

    [Fact]
    public async Task Pay_Paid_IsConfirmed_WithTheBillersReference_AndSendsTheRightBody()
    {
        var (adapter, handler) = Create(_ => Http.Json(HttpStatusCode.OK,
            """{"status":"PAID","electroCoReference":"EC-ABC","paidAt":"2026-12-12T10:00:00+00:00"}"""));

        var result = await adapter.PayAsync(Payment(), CancellationToken.None);

        Assert.Equal(BillerOutcome.Confirmed, result.Outcome);
        Assert.Equal("EC-ABC", result.BillerReference);

        var request = handler.Requests.Single();
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://electroco.test/api/v1/payments", request.Url);
        Assert.Contains("\"reference\":\"PL-1\"", request.Body);
        Assert.Contains("\"meterNumber\":\"12345678\"", request.Body);
        Assert.Contains("\"amount\":350.00", request.Body);
    }

    [Fact]
    public async Task Pay_Refused_CarriesTheBillersReason()
    {
        var (adapter, _) = Create(_ => Http.Json(HttpStatusCode.OK,
            """{"status":"REFUSED","errorCode":"METER_NOT_FOUND","message":"No meter."}"""));

        var result = await adapter.PayAsync(Payment(), CancellationToken.None);

        Assert.Equal(BillerOutcome.Refused, result.Outcome);
        Assert.Equal("METER_NOT_FOUND", result.ErrorCode);
    }

    [Fact]
    public async Task Pay_MissingField_IsRefused_WithoutCallingTheBiller()
    {
        var (adapter, handler) = Create(_ => Http.Json(HttpStatusCode.OK, "{}"));

        var result = await adapter.PayAsync(Payment(new Dictionary<string, string>()), CancellationToken.None);

        Assert.Equal(BillerOutcome.Refused, result.Outcome);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Pay_BadRequest_IsRefused()
    {
        var (adapter, _) = Create(_ => Http.Json(HttpStatusCode.BadRequest, """{"errorCode":"INVALID_METER_NUMBER","message":"bad"}"""));

        var result = await adapter.PayAsync(Payment(), CancellationToken.None);

        Assert.Equal(BillerOutcome.Refused, result.Outcome);
        Assert.Equal("INVALID_METER_NUMBER", result.ErrorCode);
    }

    [Fact]
    public async Task Pay_ServiceUnavailable_IsNotReached()
    {
        var (adapter, _) = Create(_ => Http.Json(HttpStatusCode.ServiceUnavailable, """{"errorCode":"SERVICE_UNAVAILABLE","message":"down"}"""));

        Assert.Equal(BillerOutcome.NotReached, (await adapter.PayAsync(Payment(), CancellationToken.None)).Outcome);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, """{"errorCode":"X","message":"x"}""")]
    [InlineData(HttpStatusCode.Conflict, """{"errorCode":"REFERENCE_CONFLICT","message":"x"}""")]
    [InlineData(HttpStatusCode.OK, "<html>oops</html>")]
    [InlineData(HttpStatusCode.OK, """{"status":"SOMETHING_NEW"}""")]
    [InlineData(HttpStatusCode.OK, """{"status":"PAID"}""")] // paid but no biller reference: not trustworthy
    public async Task Pay_AmbiguousAnswers_AreUnknown(HttpStatusCode status, string body)
    {
        var (adapter, _) = Create(_ => Http.Json(status, body));

        Assert.Equal(BillerOutcome.Unknown, (await adapter.PayAsync(Payment(), CancellationToken.None)).Outcome);
    }

    // ---------- status query ----------

    [Fact]
    public async Task QueryStatus_Paid_IsConfirmed()
    {
        var (adapter, handler) = Create(_ => Http.Json(HttpStatusCode.OK, """{"status":"PAID","electroCoReference":"EC-ABC"}"""));

        var result = await adapter.QueryStatusAsync("PL-1", CancellationToken.None);

        Assert.Equal(BillerOutcome.Confirmed, result.Outcome);
        Assert.Equal("http://electroco.test/api/v1/payments/PL-1", handler.Requests.Single().Url);
    }

    [Fact]
    public async Task QueryStatus_NotFound_IsNotFound()
    {
        var (adapter, _) = Create(_ => Http.Json(HttpStatusCode.NotFound, """{"errorCode":"NOT_FOUND","message":"x"}"""));

        Assert.Equal(BillerOutcome.NotFound, (await adapter.QueryStatusAsync("PL-1", CancellationToken.None)).Outcome);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task QueryStatus_CouldNotAsk_IsUnknown(HttpStatusCode status)
    {
        var (adapter, _) = Create(_ => Http.Json(status, """{"errorCode":"X","message":"x"}"""));

        Assert.Equal(BillerOutcome.Unknown, (await adapter.QueryStatusAsync("PL-1", CancellationToken.None)).Outcome);
    }

    // ---------- settlement file ----------

    [Fact]
    public async Task SettlementSource_ReadsTheV1File()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("reference,electroCoReference,meterNumber,amount,paidAt\nPL-1,EC-A,12345678,350.25,2026-12-13T09:30:00Z\n")
        });
        var source = new ElectroCoSettlementSource(new StubHttpClientFactory(handler), TestRegistry.With(10, "ELECTROCO"));

        var file = await source.FetchAsync(new DateOnly(2026, 12, 13), CancellationToken.None);

        var entry = Assert.Single(file!.Entries);
        Assert.Equal("PL-1", entry.PayLinkReference);
        Assert.Equal("EC-A", entry.BillerReference);
        Assert.Equal(350.25m, entry.Amount);
        Assert.Equal("http://electroco.test/api/v1/settlement?date=2026-12-13", handler.Requests.Single().Url);
    }
}
