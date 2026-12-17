using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TopUpNet.Mock.Dtos;
using TopUpNet.Mock.Services;

namespace TopUpNet.Mock.Tests;

public sealed class RecordingSender : ICallbackSender
{
    public ConcurrentQueue<(string Url, CallbackPayload Payload)> Calls { get; } = new();
    public Task SendAsync(string url, CallbackPayload payload, CancellationToken ct) { Calls.Enqueue((url, payload)); return Task.CompletedTask; }
}

public class TopUpEndpointTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>, IAsyncLifetime
{
    private const string CallbackUrl = "http://paylink.test/callbacks/topupnet";
    private readonly RecordingSender _sender = new();
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        var customised = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveAll<ICallbackSender>();
            services.AddSingleton<ICallbackSender>(_sender);
        }));
        _http = customised.CreateClient();
        await SetConfig(new { mode = "Normal", acceptDelayMs = 0, callbackEnabled = true, callbackDelayMs = 50, callbackOutcome = "Success", duplicateCallback = false });
    }

    public Task DisposeAsync() => Task.CompletedTask;
    private Task<HttpResponseMessage> SetConfig(object config) => _http.PostAsJsonAsync("/admin/config", config);
    private Task<HttpResponseMessage> Accept(string reference, string phone = "01012345678", decimal amount = 50m, string url = CallbackUrl) =>
        _http.PostAsJsonAsync("/api/v1/topups", new { reference, phoneNumber = phone, amount, callbackUrl = url });

    private static async Task WaitUntil(Func<bool> condition, int timeoutMs = 3000)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.ElapsedMilliseconds < timeoutMs) await Task.Delay(25);
    }

    [Fact]
    public async Task Health_ReturnsOk() => Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/health")).StatusCode);

    [Fact]
    public async Task Accept_Returns202_WithTopUpNetReference()
    {
        var response = await Accept("PL-1");
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<TopUpResponse>();
        Assert.Equal("ACCEPTED", body!.Status);
        Assert.StartsWith("TN-", body.TopUpNetReference);
    }

    [Theory]
    [InlineData("123")]
    [InlineData("01312345678")]
    [InlineData("0101234567")]
    public async Task Accept_InvalidPhone_Returns400(string phone)
    {
        var response = await Accept("PL-2", phone: phone);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("INVALID_PHONE_NUMBER", (await response.Content.ReadFromJsonAsync<ErrorResponse>())!.ErrorCode);
    }

    [Fact]
    public async Task Accept_InvalidCallbackUrl_Returns400()
    {
        var response = await Accept("PL-3", url: "not a url");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("INVALID_CALLBACK_URL", (await response.Content.ReadFromJsonAsync<ErrorResponse>())!.ErrorCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(10.123)]
    public async Task Accept_InvalidAmount_IsRejected_AndNoCallback(double amount)
    {
        var response = await Accept("PL-4", amount: (decimal)amount);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<TopUpResponse>();
        Assert.Equal("REJECTED", body!.Status);
        Assert.Equal("INVALID_AMOUNT", body.ErrorCode);
        await Task.Delay(200);
        Assert.Empty(_sender.Calls);
    }

    [Fact]
    public async Task Accept_SameReferenceDifferentAmount_Returns409()
    {
        await Accept("PL-5", amount: 50m);
        Assert.Equal(HttpStatusCode.Conflict, (await Accept("PL-5", amount: 99m)).StatusCode);
    }

    [Fact]
    public async Task Callback_IsSentOnce_WithSuccess()
    {
        await Accept("PL-6");
        await WaitUntil(() => !_sender.Calls.IsEmpty);
        await Task.Delay(200);
        var call = Assert.Single(_sender.Calls);
        Assert.Equal(CallbackUrl, call.Url);
        Assert.Equal("PL-6", call.Payload.Reference);
        Assert.Equal("SUCCESS", call.Payload.Status);
    }

    [Fact]
    public async Task RetriedAcceptRequest_DoesNotCauseASecondCallback()
    {
        await Accept("PL-7");
        await Accept("PL-7");
        await WaitUntil(() => !_sender.Calls.IsEmpty);
        await Task.Delay(300);
        Assert.Single(_sender.Calls);
    }

    [Fact]
    public async Task DuplicateCallback_SendsTheSamePayloadTwice()
    {
        await SetConfig(new { duplicateCallback = true });
        await Accept("PL-8");
        await WaitUntil(() => _sender.Calls.Count >= 2);
        var calls = _sender.Calls.ToArray();
        Assert.Equal(2, calls.Length);
        Assert.Equal(calls[0].Payload, calls[1].Payload);
    }

    [Fact]
    public async Task FailedOutcome_CallbackCarriesTheReason()
    {
        await SetConfig(new { callbackOutcome = "Failed", failureReason = "NO_CREDIT" });
        await Accept("PL-9");
        await WaitUntil(() => !_sender.Calls.IsEmpty);
        var payload = Assert.Single(_sender.Calls).Payload;
        Assert.Equal("FAILED", payload.Status);
        Assert.Equal("NO_CREDIT", payload.Reason);
    }

    [Fact]
    public async Task CallbackDisabled_NeverCallsBack_ButStatusQueryStillResolves()
    {
        await SetConfig(new { callbackEnabled = false });
        await Accept("PL-10");
        await Task.Delay(300);
        Assert.Empty(_sender.Calls);
        var status = await _http.GetFromJsonAsync<TopUpResponse>("/api/v1/topups/PL-10");
        Assert.Equal("SUCCESS", status!.Status);
    }

    [Fact]
    public async Task Status_IsAcceptedFirst_ThenFinal()
    {
        await SetConfig(new { callbackDelayMs = 400 });
        await Accept("PL-11");
        var early = await _http.GetFromJsonAsync<TopUpResponse>("/api/v1/topups/PL-11");
        await Task.Delay(700);
        var late = await _http.GetFromJsonAsync<TopUpResponse>("/api/v1/topups/PL-11");
        Assert.Equal("ACCEPTED", early!.Status);
        Assert.Equal("SUCCESS", late!.Status);
        Assert.NotNull(late.CompletedAt);
    }

    [Fact]
    public async Task Status_UnknownReference_Returns404() => Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/api/v1/topups/NOPE")).StatusCode);

    [Fact]
    public async Task Settlement_ListsCompletedSuccessfulTopUps()
    {
        await Accept("PL-12", amount: 12.5m);
        await Task.Delay(300);
        var csv = await _http.GetStringAsync($"/api/v1/settlement?date={DateTime.UtcNow:yyyy-MM-dd}");
        Assert.StartsWith("reference,topUpNetReference,phoneNumber,amount,completedAt\n", csv);
        Assert.Contains("PL-12,TN-", csv);
        Assert.Contains(",01012345678,12.50,", csv);
    }

    [Fact]
    public async Task FailMode_AcceptIsRejected_AndNoCallback()
    {
        await SetConfig(new { mode = "Fail", errorCode = "OPERATOR_BUSY" });
        var body = await (await Accept("PL-13")).Content.ReadFromJsonAsync<TopUpResponse>();
        Assert.Equal("REJECTED", body!.Status);
        Assert.Equal("OPERATOR_BUSY", body.ErrorCode);
        await Task.Delay(200);
        Assert.Empty(_sender.Calls);
    }

    [Fact]
    public async Task DownMode_Returns503()
    {
        await SetConfig(new { mode = "Down" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await Accept("PL-14")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/health")).StatusCode);
    }

    [Fact]
    public async Task Config_RejectsInvalidValues()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await SetConfig(new { acceptDelayMs = -1 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SetConfig(new { callbackDelayMs = 99_999_999 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SetConfig(new { callbackOutcome = "Maybe" })).StatusCode);
    }
}
