using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc.Testing;
using PayLink.Api.Modules.AccountsAndWallet;
using PayLink.Api.Modules.BillerCatalog;

namespace PayLink.Tests;

public sealed class ApiIntegrationTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _client;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public ApiIntegrationTests(WebApplicationFactory<Program> factory)
    {
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task HealthAndOpenApiSwagger_ReturnSuccessAndDocumentEndpoints()
    {
        var health = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        var dbHealth = await _client.GetAsync("/health/db");
        Assert.Equal(HttpStatusCode.OK, dbHealth.StatusCode);

        var swagger = await _client.GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(HttpStatusCode.OK, swagger.StatusCode);

        var json = await swagger.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var paths = doc.RootElement.GetProperty("paths");
        Assert.True(paths.EnumerateObject().Count() >= 18, "Expected OpenAPI to document Member 2 REST endpoints.");
    }

    [Fact]
    public async Task EndToEndHttpFlow_RegisterTopUpCatalogAndSupport()
    {
        // 1. Register customer
        var registerResp = await _client.PostAsJsonAsync("/api/v1/accounts/register", new
        {
            fullName = "Nadia Integration",
            phoneNumber = $"010{Random.Shared.Next(10000000, 99999999)}",
            password = "StrongPassword1"
        });
        Assert.Equal(HttpStatusCode.Created, registerResp.StatusCode);
        var profile = await registerResp.Content.ReadFromJsonAsync<AccountProfileResponse>(JsonOptions);
        Assert.NotNull(profile);

        // 2. Top up via simulated card
        using var topUpReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/accounts/{profile!.AccountId}/wallet/topups/card")
        {
            Content = JsonContent.Create(new { amount = 600.00m, cardNumber = "4111111111118888" })
        };
        topUpReq.Headers.Add("X-User-Id", profile.UserId.ToString());
        topUpReq.Headers.Add("X-User-Role", "Customer");
        var topUpResp = await _client.SendAsync(topUpReq);
        Assert.Equal(HttpStatusCode.OK, topUpResp.StatusCode);

        // 3. List active billers
        var billers = await _client.GetFromJsonAsync<List<Biller>>("/api/v1/billers", JsonOptions);
        Assert.NotNull(billers);
        Assert.Contains(billers!, b => b.Code == "ELECTROCO");

        // 4. Support blocks & unblocks account
        using var blockReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/support/accounts/{profile.AccountId}/block")
        {
            Content = JsonContent.Create(new { reason = "Integration test check" })
        };
        blockReq.Headers.Add("X-User-Role", "Support");
        var blockResp = await _client.SendAsync(blockReq);
        Assert.Equal(HttpStatusCode.OK, blockResp.StatusCode);

        using var unblockReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/support/accounts/{profile.AccountId}/unblock")
        {
            Content = JsonContent.Create(new { reason = "Cleared" })
        };
        unblockReq.Headers.Add("X-User-Role", "Support");
        var unblockResp = await _client.SendAsync(unblockReq);
        Assert.Equal(HttpStatusCode.OK, unblockResp.StatusCode);

        // 5. Admin inspects audit logs and daily totals report (FR-28)
        using var auditReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/admin/audit-logs?entityId={profile.AccountId}");
        auditReq.Headers.Add("X-User-Role", "Admin");
        var auditResp = await _client.SendAsync(auditReq);
        Assert.Equal(HttpStatusCode.OK, auditResp.StatusCode);

        using var dailyReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/admin/reports/daily-totals?date=2026-12-17");
        dailyReq.Headers.Add("X-User-Role", "Admin");
        var dailyResp = await _client.SendAsync(dailyReq);
        Assert.Equal(HttpStatusCode.OK, dailyResp.StatusCode);

        using var refundListReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/support/refund-requests");
        refundListReq.Headers.Add("X-User-Role", "Support");
        var refundListResp = await _client.SendAsync(refundListReq);
        Assert.Equal(HttpStatusCode.OK, refundListResp.StatusCode);
    }
}
