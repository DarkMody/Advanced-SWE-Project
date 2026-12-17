using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using ElectroCo.Mock.Dtos;
using Microsoft.AspNetCore.Mvc.Testing;

namespace ElectroCo.Mock.Tests;

public class ElectroCoEndpointTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>, IAsyncLifetime
{
    private readonly HttpClient _client = factory.CreateClient();
    public async Task InitializeAsync()
    {
        await _client.PostAsync("/admin/reset", null);
        await SetConfig(new { mode = "Normal", delayMs = 0, errorCode = "BILLER_REJECTED", recordPaymentOnTimeout = true });
    }
    public Task DisposeAsync() => Task.CompletedTask;
    private Task<HttpResponseMessage> SetConfig(object config) => _client.PostAsJsonAsync("/admin/config", config);
    private Task<HttpResponseMessage> Pay(string reference, string meter = "12345678", decimal amount = 350m) =>
        _client.PostAsJsonAsync("/api/v1/payments", new { reference, meterNumber = meter, amount });
    private static string Today => DateTime.UtcNow.ToString("yyyy-MM-dd");
    private async Task<string> Settlement() => await _client.GetStringAsync($"/api/v1/settlement?date={Today}");
    private static int Count(string text, string needle) => text.Split('\n').Count(line => line.StartsWith(needle + ","));

    [Fact] public async Task Health_ReturnsOk() => Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("/health")).StatusCode);

    [Fact]
    public async Task Inquiry_KnownMeter_ReturnsBill()
    {
        var response = await _client.GetAsync("/api/v1/bills/12345678");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var bill = await response.Content.ReadFromJsonAsync<BillInquiryResponse>();
        Assert.Equal("Sara Ahmed", bill!.CustomerName); Assert.Equal(350m, bill.AmountDue); Assert.Equal("EGP", bill.Currency);
    }

    [Fact] public async Task Inquiry_MeterWithNothingDue_ReturnsZero() => Assert.Equal(0m, (await _client.GetFromJsonAsync<BillInquiryResponse>("/api/v1/bills/45678901"))!.AmountDue);
    [Fact] public async Task Inquiry_UnknownMeter_Returns404() => Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync("/api/v1/bills/99999999")).StatusCode);
    [Fact] public async Task Inquiry_MalformedMeter_Returns400() => Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync("/api/v1/bills/abc")).StatusCode);

    [Fact]
    public async Task Pay_Valid_ReturnsPaid()
    {
        var response = await Pay("PL-100");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<PaymentResponse>();
        Assert.Equal("PAID", body!.Status); Assert.StartsWith("EC-", body.ElectroCoReference); Assert.NotNull(body.PaidAt);
    }

    [Fact]
    public async Task Pay_SameReferenceTwice_ReturnsSameResult_AndRecordsOnce()
    {
        var first = await (await Pay("PL-101")).Content.ReadFromJsonAsync<PaymentResponse>();
        var second = await (await Pay("PL-101")).Content.ReadFromJsonAsync<PaymentResponse>();
        Assert.Equal(first!.ElectroCoReference, second!.ElectroCoReference); Assert.Equal(1, Count(await Settlement(), "PL-101"));
    }

    [Fact]
    public async Task Pay_SameReferenceDifferentAmount_Returns409()
    {
        await Pay("PL-102", amount:350m); var response=await Pay("PL-102", amount:400m);
        Assert.Equal(HttpStatusCode.Conflict,response.StatusCode);
    }

    [Theory][InlineData(0)][InlineData(-5)][InlineData(10.123)]
    public async Task Pay_InvalidAmount_IsRefused_AndNotRecorded(double amount)
    {
        var response=await Pay("PL-103",amount:(decimal)amount); Assert.Equal(HttpStatusCode.OK,response.StatusCode);
        var body=await response.Content.ReadFromJsonAsync<PaymentResponse>(); Assert.Equal("REFUSED",body!.Status); Assert.Equal("INVALID_AMOUNT",body.ErrorCode);
        Assert.Equal(HttpStatusCode.NotFound,(await _client.GetAsync("/api/v1/payments/PL-103")).StatusCode);
    }

    [Fact]
    public async Task Pay_UnknownMeter_IsRefused()
    {
        var body=await (await Pay("PL-104",meter:"99999999")).Content.ReadFromJsonAsync<PaymentResponse>();
        Assert.Equal("REFUSED",body!.Status); Assert.Equal("METER_NOT_FOUND",body.ErrorCode);
    }

    [Fact] public async Task Pay_MissingReference_Returns400() => Assert.Equal(HttpStatusCode.BadRequest,(await _client.PostAsJsonAsync("/api/v1/payments",new {meterNumber="12345678",amount=10m})).StatusCode);

    [Fact]
    public async Task Pay_ParallelRequestsWithSameReference_RecordOnce()
    {
        var responses=await Task.WhenAll(Enumerable.Range(0,30).Select(_=>Pay("PL-105")));
        var bodies=await Task.WhenAll(responses.Select(r=>r.Content.ReadFromJsonAsync<PaymentResponse>()));
        Assert.All(responses,r=>Assert.Equal(HttpStatusCode.OK,r.StatusCode));
        Assert.Single(bodies.Select(b=>b!.ElectroCoReference).Distinct()); Assert.Equal(1,Count(await Settlement(),"PL-105"));
    }

    [Fact] public async Task Status_RecordedPayment_ReturnsPaid() { await Pay("PL-106"); Assert.Equal("PAID",(await _client.GetFromJsonAsync<PaymentResponse>("/api/v1/payments/PL-106"))!.Status); }
    [Fact] public async Task Status_UnknownReference_Returns404() => Assert.Equal(HttpStatusCode.NotFound,(await _client.GetAsync("/api/v1/payments/NOPE")).StatusCode);

    [Fact]
    public async Task Settlement_ListsRecordedPayments_WithHeader()
    {
        await Pay("PL-107",amount:12.5m); var csv=await Settlement();
        Assert.StartsWith("reference,electroCoReference,meterNumber,amount,paidAt\n",csv); Assert.Contains("PL-107,EC-",csv); Assert.Contains(",12345678,12.50,",csv);
    }

    [Fact] public async Task Settlement_BadDate_Returns400() => Assert.Equal(HttpStatusCode.BadRequest,(await _client.GetAsync("/api/v1/settlement?date=11-12-2026")).StatusCode);

    [Fact]
    public async Task FailMode_Payment_IsRefusedWithConfiguredCode_AndNotRecorded()
    {
        await SetConfig(new {mode="Fail",errorCode="METER_SUSPENDED"}); var body=await (await Pay("PL-108")).Content.ReadFromJsonAsync<PaymentResponse>();
        Assert.Equal("REFUSED",body!.Status); Assert.Equal("METER_SUSPENDED",body.ErrorCode); await SetConfig(new {mode="Normal"});
        Assert.Equal(HttpStatusCode.NotFound,(await _client.GetAsync("/api/v1/payments/PL-108")).StatusCode);
    }

    [Fact] public async Task FailMode_Inquiry_Returns422() { await SetConfig(new {mode="Fail"}); Assert.Equal(HttpStatusCode.UnprocessableEntity,(await _client.GetAsync("/api/v1/bills/12345678")).StatusCode); }
    [Fact] public async Task DownMode_ReturnsServiceUnavailable() { await SetConfig(new {mode="Down"}); Assert.Equal(HttpStatusCode.ServiceUnavailable,(await _client.GetAsync("/api/v1/bills/12345678")).StatusCode); Assert.Equal(HttpStatusCode.ServiceUnavailable,(await Pay("PL-109")).StatusCode); Assert.Equal(HttpStatusCode.OK,(await _client.GetAsync("/health")).StatusCode); }

    [Fact]
    public async Task Delay_IsApplied()
    {
        await SetConfig(new {delayMs=300}); var timer=Stopwatch.StartNew(); await _client.GetAsync("/api/v1/bills/12345678"); timer.Stop();
        Assert.True(timer.ElapsedMilliseconds>=250,$"expected >= 250 ms, got {timer.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task Config_PartialUpdate_ChangesOnlyTheGivenFields()
    {
        await SetConfig(new {delayMs=123}); var config=await _client.GetFromJsonAsync<MockConfigResponse>("/admin/config", new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } });
        Assert.Equal(123,config!.DelayMs); Assert.Equal(ElectroCo.Mock.Models.MockMode.Normal,config.Mode); Assert.Equal("BILLER_REJECTED",config.ErrorCode);
    }

    [Fact] public async Task Config_InvalidDelay_Returns400() { Assert.Equal(HttpStatusCode.BadRequest,(await SetConfig(new {delayMs=-1})).StatusCode); Assert.Equal(HttpStatusCode.BadRequest,(await SetConfig(new {delayMs=999999})).StatusCode); }
    [Fact] public async Task Config_InvalidMode_Returns400() { Assert.Equal(HttpStatusCode.BadRequest,(await SetConfig(new {mode="Banana"})).StatusCode); }
}
