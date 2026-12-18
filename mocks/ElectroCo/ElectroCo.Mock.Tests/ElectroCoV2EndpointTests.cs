using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ElectroCo.Mock.Services;
using Microsoft.AspNetCore.Mvc.Testing;

namespace ElectroCo.Mock.Tests;

public class ElectroCoV2EndpointTests(WebApplicationFactory<Program> factory)
    : IClassFixture<WebApplicationFactory<Program>>, IAsyncLifetime
{
    private const string Key = SigningOptions.DevelopmentKey;
    private readonly HttpClient _client = factory.CreateClient();

    public async Task InitializeAsync()
    {
        await _client.PostAsync("/admin/reset", null);
        await _client.PostAsJsonAsync("/admin/config", new
        {
            mode = "Normal",
            delayMs = 0,
            errorCode = "BILLER_REJECTED",
            recordPaymentOnTimeout = true
        });
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private static HttpRequestMessage Signed(HttpMethod method, string target, string body = "", string? key = null, long? timestamp = null)
    {
        var ts = (timestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToString();
        var request = new HttpRequestMessage(method, target);
        if (body.Length > 0)
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        request.Headers.Add("X-Timestamp", ts);
        request.Headers.Add("X-Signature", RequestSigner.Compute(key ?? Key, ts, method.Method, target, body));
        return request;
    }

    private static string PayBody(string clientRef, long piasters, string meter = "12345678") =>
        JsonSerializer.Serialize(new { client_ref = clientRef, meter_no = meter, amount_piasters = piasters });

    [Fact]
    public async Task Bill_ReturnsSnakeCaseFieldsAndAmountInPiasters()
    {
        using var response = await _client.SendAsync(Signed(HttpMethod.Get, "/api/v2/meters/12345678/bill"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(35000, json.RootElement.GetProperty("amount_due_piasters").GetInt64());
        Assert.Equal("Sara Ahmed", json.RootElement.GetProperty("holder_name").GetString());
        Assert.Equal("EGP", json.RootElement.GetProperty("currency").GetString());
        Assert.Equal("12345678", json.RootElement.GetProperty("meter_no").GetString());
    }

    [Fact]
    public async Task Pay_UsesPiastersAndClientReference_IsIdempotent()
    {
        var body = PayBody("V2-1", 35000);
        using var first = await _client.SendAsync(Signed(HttpMethod.Post, "/api/v2/transactions", body));
        using var second = await _client.SendAsync(Signed(HttpMethod.Post, "/api/v2/transactions", body));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using var firstJson = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
        using var secondJson = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
        Assert.Equal("SUCCESS", firstJson.RootElement.GetProperty("result").GetString());
        Assert.Equal(firstJson.RootElement.GetProperty("tx_id").GetString(), secondJson.RootElement.GetProperty("tx_id").GetString());
    }

    [Fact]
    public async Task ReusingClientReferenceWithDifferentData_ReturnsConflict()
    {
        using var first = await _client.SendAsync(Signed(HttpMethod.Post, "/api/v2/transactions", PayBody("V2-2", 35000)));
        using var second = await _client.SendAsync(Signed(HttpMethod.Post, "/api/v2/transactions", PayBody("V2-2", 100)));
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task ZeroPiasters_IsDeclined()
    {
        using var response = await _client.SendAsync(Signed(HttpMethod.Post, "/api/v2/transactions", PayBody("V2-3", 0)));
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("DECLINED", json.RootElement.GetProperty("result").GetString());
        Assert.Equal("INVALID_AMOUNT", json.RootElement.GetProperty("reason_code").GetString());
    }

    [Fact]
    public async Task Status_ReturnsSuccessOrNotFound()
    {
        using var payment = await _client.SendAsync(Signed(HttpMethod.Post, "/api/v2/transactions", PayBody("V2-4", 1000)));
        using var found = await _client.SendAsync(Signed(HttpMethod.Get, "/api/v2/transactions/V2-4"));
        using var missing = await _client.SendAsync(Signed(HttpMethod.Get, "/api/v2/transactions/NOPE"));

        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Settlement_ListsAmountsInPiasters()
    {
        using var payment = await _client.SendAsync(Signed(HttpMethod.Post, "/api/v2/transactions", PayBody("V2-5", 1250)));
        var target = $"/api/v2/settlement?date={DateTime.UtcNow:yyyy-MM-dd}";
        using var response = await _client.SendAsync(Signed(HttpMethod.Get, target));
        var csv = await response.Content.ReadAsStringAsync();

        Assert.StartsWith("client_ref,tx_id,meter_no,amount_piasters,processed_at\n", csv);
        Assert.Contains("V2-5,EC-", csv);
        Assert.Contains(",12345678,1250,", csv);
    }

    [Fact]
    public async Task V1AndV2ShareTheSameRecordedPayments()
    {
        using var payment = await _client.SendAsync(Signed(HttpMethod.Post, "/api/v2/transactions", PayBody("V2-6", 5000)));
        using var v1 = await _client.GetAsync("/api/v1/payments/V2-6");
        Assert.Equal(HttpStatusCode.OK, v1.StatusCode);
    }

    [Fact]
    public async Task UnsignedWrongKeyTamperedOrExpiredRequests_AreRejected()
    {
        using var unsigned = await _client.GetAsync("/api/v2/meters/12345678/bill");
        using var wrongKey = await _client.SendAsync(Signed(HttpMethod.Get, "/api/v2/meters/12345678/bill", key: "wrong-key"));
        var tampered = Signed(HttpMethod.Post, "/api/v2/transactions", PayBody("V2-7", 1000));
        tampered.Content = new StringContent(PayBody("V2-7", 999999), Encoding.UTF8, "application/json");
        using var changedBody = await _client.SendAsync(tampered);
        var oldTimestamp = DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeSeconds();
        using var expired = await _client.SendAsync(Signed(HttpMethod.Get, "/api/v2/meters/12345678/bill", timestamp: oldTimestamp));

        Assert.Equal(HttpStatusCode.Unauthorized, unsigned.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongKey.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, changedBody.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
    }

    [Fact]
    public async Task DownMode_Returns503()
    {
        await _client.PostAsJsonAsync("/admin/config", new { mode = "Down" });
        using var response = await _client.SendAsync(Signed(HttpMethod.Get, "/api/v2/meters/12345678/bill"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }
}