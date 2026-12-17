using System.Net;
using Microsoft.Extensions.Configuration;
using PayLink.Api.BillerIntegration.Adapters.TopUpNet;
using PayLink.Api.BillerIntegration.Configuration;
using PayLink.Api.BillerIntegration.Contracts;

namespace PayLink.Tests.BillerIntegration;

public class TopUpNetAdapterTests
{
    private const string CallbackUrl = "http://api.test/api/callbacks/topupnet";
    private static readonly IReadOnlyDictionary<string, string> Phone = new Dictionary<string, string> { [BillerFieldNames.PhoneNumber] = "01012345678" };

    private static IBillerRegistry Registry(string? callbackUrl = CallbackUrl) =>
        new ConfigurationBillerRegistry(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["TOPUPNET:Protocol"] = "ASYNC",
            ["TOPUPNET:BaseUrl"] = "http://topupnet.test",
            ["TOPUPNET:Extra:CallbackUrl"] = callbackUrl
        }).Build());

    private static (TopUpNetAdapter Adapter, StubHandler Handler) Create(Func<HttpRequestMessage, HttpResponseMessage> respond, string? callbackUrl = CallbackUrl)
    {
        var handler = new StubHandler(respond);
        return (new TopUpNetAdapter(new StubHttpClientFactory(handler), Registry(callbackUrl)), handler);
    }

    private static BillerPaymentRequest Payment(IReadOnlyDictionary<string, string>? fields = null) =>
        new("PL-1", "TOPUPNET", 50.00m, fields ?? Phone);

    // ---------- payment ----------

    [Fact]
    public async Task Pay_Accepted_IsPending_WithTheTopUpNetReference_AndSendsTheCallbackUrl()
    {
        var (adapter, handler) = Create(_ => Http.Json(HttpStatusCode.Accepted,
            """{"status":"ACCEPTED","reference":"PL-1","topUpNetReference":"TN-ABC"}"""));

        var result = await adapter.PayAsync(Payment(), CancellationToken.None);

        Assert.Equal(BillerOutcome.Pending, result.Outcome);
        Assert.Equal("TN-ABC", result.BillerReference);

        var request = handler.Requests.Single();
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://topupnet.test/api/v1/topups", request.Url);
        Assert.Contains("\"reference\":\"PL-1\"", request.Body);
        Assert.Contains("\"phoneNumber\":\"01012345678\"", request.Body);
        Assert.Contains("\"amount\":50.00", request.Body);
        Assert.Contains($"\"callbackUrl\":\"{CallbackUrl}\"", request.Body);
    }

    [Fact]
    public async Task Pay_Rejected_IsRefused_WithTheBillersReason()
    {
        var (adapter, _) = Create(_ => Http.Json(HttpStatusCode.OK,
            """{"status":"REJECTED","errorCode":"OPERATOR_UNAVAILABLE","message":"busy"}"""));

        var result = await adapter.PayAsync(Payment(), CancellationToken.None);

        Assert.Equal(BillerOutcome.Refused, result.Outcome);
        Assert.Equal("OPERATOR_UNAVAILABLE", result.ErrorCode);
    }

    [Fact]
    public async Task Pay_BadRequest_IsRefused()
    {
        var (adapter, _) = Create(_ => Http.Json(HttpStatusCode.BadRequest, """{"errorCode":"INVALID_PHONE_NUMBER","message":"bad"}"""));

        var result = await adapter.PayAsync(Payment(), CancellationToken.None);

        Assert.Equal(BillerOutcome.Refused, result.Outcome);
        Assert.Equal("INVALID_PHONE_NUMBER", result.ErrorCode);
    }

    [Fact]
    public async Task Pay_ServiceUnavailable_IsNotReached()
    {
        var (adapter, _) = Create(_ => Http.Json(HttpStatusCode.ServiceUnavailable, """{"errorCode":"SERVICE_UNAVAILABLE","message":"down"}"""));

        Assert.Equal(BillerOutcome.NotReached, (await adapter.PayAsync(Payment(), CancellationToken.None)).Outcome);
    }

    [Theory]
    [InlineData(HttpStatusCode.Conflict, """{"errorCode":"REFERENCE_CONFLICT","message":"x"}""")]
    [InlineData(HttpStatusCode.InternalServerError, """{"errorCode":"X","message":"x"}""")]
    [InlineData(HttpStatusCode.Accepted, """{"status":"ACCEPTED"}""")]      // accepted but no reference
    [InlineData(HttpStatusCode.Accepted, "<html>oops</html>")]
    [InlineData(HttpStatusCode.OK, """{"status":"SOMETHING_NEW"}""")]
    public async Task Pay_AmbiguousAnswers_AreUnknown(HttpStatusCode status, string body)
    {
        var (adapter, _) = Create(_ => Http.Json(status, body));

        Assert.Equal(BillerOutcome.Unknown, (await adapter.PayAsync(Payment(), CancellationToken.None)).Outcome);
    }

    [Fact]
    public async Task Pay_MissingPhone_IsRefused_WithoutCallingTheBiller()
    {
        var (adapter, handler) = Create(_ => Http.Json(HttpStatusCode.Accepted, "{}"));

        var result = await adapter.PayAsync(Payment(new Dictionary<string, string>()), CancellationToken.None);

        Assert.Equal(BillerOutcome.Refused, result.Outcome);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Pay_WithoutACallbackUrl_IsASetupError_AndNothingIsSent()
    {
        var (adapter, handler) = Create(_ => Http.Json(HttpStatusCode.Accepted, "{}"), callbackUrl: null);

        await Assert.ThrowsAsync<BillerConfigurationException>(() => adapter.PayAsync(Payment(), CancellationToken.None));
        Assert.Empty(handler.Requests);
    }

    // ---------- inquiry ----------

    [Fact]
    public async Task Inquire_IsNotSupported_AndNothingIsSent()
    {
        var (adapter, handler) = Create(_ => Http.Json(HttpStatusCode.OK, "{}"));

        var result = await adapter.InquireAsync(new BillInquiryRequest("TOPUPNET", Phone), CancellationToken.None);

        Assert.Equal(InquiryStatus.Rejected, result.Status);
        Assert.Equal("INQUIRY_NOT_SUPPORTED", result.ErrorCode);
        Assert.Empty(handler.Requests);
    }

    // ---------- status query ----------

    [Fact]
    public async Task QueryStatus_Accepted_IsStillPending()
    {
        var (adapter, handler) = Create(_ => Http.Json(HttpStatusCode.OK, """{"status":"ACCEPTED","reference":"PL-1","topUpNetReference":"TN-ABC"}"""));

        var result = await adapter.QueryStatusAsync("PL-1", CancellationToken.None);

        Assert.Equal(BillerOutcome.Pending, result.Outcome);
        Assert.Equal("http://topupnet.test/api/v1/topups/PL-1", handler.Requests.Single().Url);
    }

    [Fact]
    public async Task QueryStatus_Success_IsConfirmed()
    {
        var (adapter, _) = Create(_ => Http.Json(HttpStatusCode.OK, """{"status":"SUCCESS","reference":"PL-1","topUpNetReference":"TN-ABC"}"""));

        var result = await adapter.QueryStatusAsync("PL-1", CancellationToken.None);

        Assert.Equal(BillerOutcome.Confirmed, result.Outcome);
        Assert.Equal("TN-ABC", result.BillerReference);
    }

    [Fact]
    public async Task QueryStatus_Failed_IsRefused_WithTheReason()
    {
        var (adapter, _) = Create(_ => Http.Json(HttpStatusCode.OK, """{"status":"FAILED","reference":"PL-1","topUpNetReference":"TN-ABC","reason":"NO_CREDIT"}"""));

        var result = await adapter.QueryStatusAsync("PL-1", CancellationToken.None);

        Assert.Equal(BillerOutcome.Refused, result.Outcome);
        Assert.Equal("NO_CREDIT", result.ErrorCode);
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
}
