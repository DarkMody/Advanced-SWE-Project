using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using PayLink.Api.BillerIntegration.Adapters.ElectroCo;
using PayLink.Api.BillerIntegration.Configuration;
using PayLink.Api.BillerIntegration.Contracts;

namespace PayLink.Tests.BillerIntegration;

public class ElectroCoAdapterTests
{
    private const string Key = "test-signing-key";
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);
    private static readonly IReadOnlyDictionary<string, string> Meter = new Dictionary<string, string> { [BillerFieldNames.MeterNumber] = "12345678" };

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Like the shared stub, but also records the request headers (the signature is in them).</summary>
    private sealed class SignedStubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url, string? Body, IReadOnlyDictionary<string, string> Headers)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value));
            Requests.Add((request.Method, request.RequestUri!.ToString(), body, headers));
            return respond(request);
        }
    }

    private static IBillerRegistry Registry(string? signingKey = Key)
    {
        var values = new Dictionary<string, string?>
        {
            ["ELECTROCO:Protocol"] = "REST_JSON",
            ["ELECTROCO:BaseUrl"] = "http://electroco.test",
            ["ELECTROCO:Extra:SigningKey"] = signingKey
        };
        return new ConfigurationBillerRegistry(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
    }

    private static (ElectroCoAdapter Adapter, SignedStubHandler Handler) Create(Func<HttpRequestMessage, HttpResponseMessage> respond, string? signingKey = Key)
    {
        var handler = new SignedStubHandler(respond);
        return (new ElectroCoAdapter(new StubHttpClientFactory(handler), Registry(signingKey), new FixedClock()), handler);
    }

    private static BillerPaymentRequest Payment(decimal amount = 350.00m, IReadOnlyDictionary<string, string>? fields = null) =>
        new("PL-1", "ELECTROCO", amount, fields ?? Meter);

    // Independent of the production signer, so a mistake in it cannot hide itself.
    private static string ExpectedSignature(string method, string target, string body)
    {
        var data = $"{Now.ToUnixTimeSeconds()}\n{method}\n{target}\n{body}";
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Key), Encoding.UTF8.GetBytes(data))).ToLowerInvariant();
    }

    // ---------- inquiry ----------

    [Fact]
    public async Task Inquire_Found_ConvertsPiastersToEgp_AndCallsTheV2Url()
    {
        var (adapter, handler) = Create(_ => Http.Json(HttpStatusCode.OK,
            """{"meter_no":"12345678","holder_name":"Sara Ahmed","amount_due_piasters":35050,"currency":"EGP","bill_ref":"BILL-1"}"""));

        var result = await adapter.InquireAsync(new BillInquiryRequest("ELECTROCO", Meter), CancellationToken.None);

        Assert.Equal(InquiryStatus.Found, result.Status);
        Assert.Equal(350.50m, result.AmountDue);
        Assert.Equal("Sara Ahmed", result.CustomerName);
        Assert.Equal("BILL-1", result.BillReference);
        Assert.Equal("http://electroco.test/api/v2/meters/12345678/bill", handler.Requests.Single().Url);
    }

    [Fact]
    public async Task Inquire_UnknownMeter_IsNotFound()
    {
        var (adapter, _) = Create(_ => Http.Json(HttpStatusCode.NotFound, """{"error_code":"METER_UNKNOWN","error_message":"No meter."}"""));

        var result = await adapter.InquireAsync(new BillInquiryRequest("ELECTROCO", Meter), CancellationToken.None);

        Assert.Equal(InquiryStatus.NotFound, result.Status);
        Assert.Equal("METER_UNKNOWN", result.ErrorCode);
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
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task Inquire_ServerErrorsAndBadSignature_AreUnavailable(HttpStatusCode status)
    {
        var (adapter, _) = Create(_ => Http.Json(status, """{"error_code":"X","error_message":"x"}"""));

        Assert.Equal(InquiryStatus.Unavailable, (await adapter.InquireAsync(new BillInquiryRequest("ELECTROCO", Meter), CancellationToken.None)).Status);
    }

    [Fact]
    public async Task Inquire_UnreadableBody_IsUnavailable()
    {
        var (adapter, _) = Create(_ => Http.Json(HttpStatusCode.OK, "<html>oops</html>"));

        Assert.Equal(InquiryStatus.Unavailable, (await adapter.InquireAsync(new BillInquiryRequest("ELECTROCO", Meter), CancellationToken.None)).Status);
    }

    // ---------- payment ----------

    [Fact]
    public async Task Pay_Success_IsConfirmed_WithTheTransactionId_AndSendsPiastersInV2Fields()
    {
        var (adapter, handler) = Create(_ => Http.Json(HttpStatusCode.OK,
            """{"result":"SUCCESS","tx_id":"EC-ABC","processed_at":"2026-12-13T10:00:00+00:00"}"""));

        var result = await adapter.PayAsync(Payment(350.25m), CancellationToken.None);

        Assert.Equal(BillerOutcome.Confirmed, result.Outcome);
        Assert.Equal("EC-ABC", result.BillerReference);

        var request = handler.Requests.Single();
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://electroco.test/api/v2/transactions", request.Url);
        Assert.Contains("\"client_ref\":\"PL-1\"", request.Body);
        Assert.Contains("\"meter_no\":\"12345678\"", request.Body);
        Assert.Contains("\"amount_piasters\":35025", request.Body); // 350.25 EGP
    }

    [Fact]
    public async Task Pay_SignsTheRequest()
    {
        var (adapter, handler) = Create(_ => Http.Json(HttpStatusCode.OK, """{"result":"SUCCESS","tx_id":"EC-ABC"}"""));

        await adapter.PayAsync(Payment(), CancellationToken.None);

        var request = handler.Requests.Single();
        Assert.Equal(Now.ToUnixTimeSeconds().ToString(), request.Headers["X-Timestamp"]);
        Assert.Equal(ExpectedSignature("POST", "/api/v2/transactions", request.Body!), request.Headers["X-Signature"]);
    }

    [Fact]
    public async Task Inquire_SignsTheRequest_WithAnEmptyBody()
    {
        var (adapter, handler) = Create(_ => Http.Json(HttpStatusCode.OK,
            """{"meter_no":"12345678","holder_name":"x","amount_due_piasters":100,"currency":"EGP","bill_ref":"b"}"""));

        await adapter.InquireAsync(new BillInquiryRequest("ELECTROCO", Meter), CancellationToken.None);

        Assert.Equal(ExpectedSignature("GET", "/api/v2/meters/12345678/bill", ""), handler.Requests.Single().Headers["X-Signature"]);
    }

    [Fact]
    public async Task Pay_Declined_CarriesTheBillersReason()
    {
        var (adapter, _) = Create(_ => Http.Json(HttpStatusCode.OK,
            """{"result":"DECLINED","reason_code":"METER_UNKNOWN","reason":"No meter."}"""));

        var result = await adapter.PayAsync(Payment(), CancellationToken.None);

        Assert.Equal(BillerOutcome.Refused, result.Outcome);
        Assert.Equal("METER_UNKNOWN", result.ErrorCode);
    }

    [Fact]
    public async Task Pay_MissingField_IsRefused_WithoutCallingTheBiller()
    {
        var (adapter, handler) = Create(_ => Http.Json(HttpStatusCode.OK, "{}"));

        var result = await adapter.PayAsync(Payment(fields: new Dictionary<string, string>()), CancellationToken.None);

        Assert.Equal(BillerOutcome.Refused, result.Outcome);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(10.123)]
    public async Task Pay_AmountThatCannotBeSentInPiasters_IsRefused_WithoutCallingTheBiller(double amount)
    {
        var (adapter, handler) = Create(_ => Http.Json(HttpStatusCode.OK, "{}"));

        var result = await adapter.PayAsync(Payment((decimal)amount), CancellationToken.None);

        Assert.Equal(BillerOutcome.Refused, result.Outcome);
        Assert.Equal("INVALID_AMOUNT", result.ErrorCode);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Pay_BadRequest_IsRefused()
    {
        var (adapter, _) = Create(_ => Http.Json(HttpStatusCode.BadRequest, """{"error_code":"INVALID_METER","error_message":"bad"}"""));

        var result = await adapter.PayAsync(Payment(), CancellationToken.None);

        Assert.Equal(BillerOutcome.Refused, result.Outcome);
        Assert.Equal("INVALID_METER", result.ErrorCode);
    }

    [Fact]
    public async Task Pay_SignatureRejected_IsRefused_BecauseNothingWasProcessed()
    {
        var (adapter, _) = Create(_ => Http.Json(HttpStatusCode.Unauthorized, """{"error_code":"INVALID_SIGNATURE","error_message":"bad"}"""));

        var result = await adapter.PayAsync(Payment(), CancellationToken.None);

        Assert.Equal(BillerOutcome.Refused, result.Outcome);
        Assert.Equal("INVALID_SIGNATURE", result.ErrorCode);
    }

    [Fact]
    public async Task Pay_ServiceUnavailable_IsNotReached()
    {
        var (adapter, _) = Create(_ => Http.Json(HttpStatusCode.ServiceUnavailable, """{"error_code":"SERVICE_UNAVAILABLE","error_message":"down"}"""));

        Assert.Equal(BillerOutcome.NotReached, (await adapter.PayAsync(Payment(), CancellationToken.None)).Outcome);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, """{"error_code":"X","error_message":"x"}""")]
    [InlineData(HttpStatusCode.Conflict, """{"error_code":"REFERENCE_CONFLICT","error_message":"x"}""")]
    [InlineData(HttpStatusCode.OK, "<html>oops</html>")]
    [InlineData(HttpStatusCode.OK, """{"result":"SOMETHING_NEW"}""")]
    [InlineData(HttpStatusCode.OK, """{"result":"SUCCESS"}""")] // success but no transaction id: not trustworthy
    public async Task Pay_AmbiguousAnswers_AreUnknown(HttpStatusCode status, string body)
    {
        var (adapter, _) = Create(_ => Http.Json(status, body));

        Assert.Equal(BillerOutcome.Unknown, (await adapter.PayAsync(Payment(), CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task MissingSigningKey_IsASetupError()
    {
        var (adapter, handler) = Create(_ => Http.Json(HttpStatusCode.OK, "{}"), signingKey: null);

        await Assert.ThrowsAsync<BillerConfigurationException>(() => adapter.PayAsync(Payment(), CancellationToken.None));
        Assert.Empty(handler.Requests);
    }

    // ---------- status query ----------

    [Fact]
    public async Task QueryStatus_Success_IsConfirmed()
    {
        var (adapter, handler) = Create(_ => Http.Json(HttpStatusCode.OK, """{"result":"SUCCESS","tx_id":"EC-ABC"}"""));

        var result = await adapter.QueryStatusAsync("PL-1", CancellationToken.None);

        Assert.Equal(BillerOutcome.Confirmed, result.Outcome);
        Assert.Equal("http://electroco.test/api/v2/transactions/PL-1", handler.Requests.Single().Url);
    }

    [Fact]
    public async Task QueryStatus_NotFound_IsNotFound()
    {
        var (adapter, _) = Create(_ => Http.Json(HttpStatusCode.NotFound, """{"error_code":"TX_UNKNOWN","error_message":"x"}"""));

        Assert.Equal(BillerOutcome.NotFound, (await adapter.QueryStatusAsync("PL-1", CancellationToken.None)).Outcome);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task QueryStatus_CouldNotAsk_IsUnknown(HttpStatusCode status)
    {
        var (adapter, _) = Create(_ => Http.Json(status, """{"error_code":"X","error_message":"x"}"""));

        Assert.Equal(BillerOutcome.Unknown, (await adapter.QueryStatusAsync("PL-1", CancellationToken.None)).Outcome);
    }

    // ---------- settlement file ----------

    [Fact]
    public async Task SettlementSource_ConvertsPiastersToEgp_AndSignsTheRequest()
    {
        var handler = new SignedStubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("client_ref,tx_id,meter_no,amount_piasters,processed_at\nPL-1,EC-A,12345678,35025,2026-12-13T09:30:00Z\n")
        });
        var source = new ElectroCoSettlementSource(new StubHttpClientFactory(handler), Registry(), new FixedClock());

        var file = await source.FetchAsync(new DateOnly(2026, 12, 13), CancellationToken.None);

        var entry = Assert.Single(file!.Entries);
        Assert.Equal("PL-1", entry.PayLinkReference);
        Assert.Equal("EC-A", entry.BillerReference);
        Assert.Equal(350.25m, entry.Amount);
        var request = handler.Requests.Single();
        Assert.Equal("http://electroco.test/api/v2/settlement?date=2026-12-13", request.Url);
        Assert.Equal(ExpectedSignature("GET", "/api/v2/settlement?date=2026-12-13", ""), request.Headers["X-Signature"]);
    }
}
