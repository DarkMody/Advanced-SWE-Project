using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace PayLink.Tests;

public sealed class SwaggerTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public SwaggerTests(WebApplicationFactory<Program> factory) => _factory = factory;

    private async Task<JsonElement> GetSpecAsync()
    {
        var response = await _factory.CreateClient().GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
    }

    private static JsonProperty FindPath(JsonElement spec, string path) =>
        spec.GetProperty("paths").EnumerateObject()
            .Single(p => string.Equals(p.Name.TrimEnd('/'), path, StringComparison.OrdinalIgnoreCase));

    [Fact]
    public async Task SwaggerUi_IsServed_AndRootRedirectsToIt()
    {
        var ui = await _factory.CreateClient().GetAsync("/swagger/index.html");
        Assert.Equal(HttpStatusCode.OK, ui.StatusCode);
        Assert.Contains("text/html", ui.Content.Headers.ContentType?.MediaType);

        var noRedirect = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var root = await noRedirect.GetAsync("/");
        Assert.True(root.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.TemporaryRedirect);
        Assert.Equal("/swagger", root.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task Spec_ListsMinimalApiEndpointsAndControllers()
    {
        var spec = await GetSpecAsync();

        foreach (var path in new[]
                 {
                     "/api/v1/accounts/register",
                     "/api/v1/billers",
                     "/api/v1/payments/inquiry",
                     "/api/v1/payments",
                     "/api/v1/support/refund-requests",
                     "/api/v1/admin/audit-logs",
                     "/api/admin/notifications/sms-provider",
                     "/api/admin/reconciliation",
                     "/api/callbacks/topupnet",
                     "/health"
                 })
        {
            FindPath(spec, path);
        }
    }

    [Fact]
    public async Task Spec_DefinesActorHeaders_AsApiKeySchemesSentOnEveryOperation()
    {
        var spec = await GetSpecAsync();
        var schemes = spec.GetProperty("components").GetProperty("securitySchemes");

        var definition = schemes.GetProperty("UserIdHeader");
        Assert.Equal("apiKey", definition.GetProperty("type").GetString());
        Assert.Equal("header", definition.GetProperty("in").GetString());
        Assert.Equal("X-User-Id", definition.GetProperty("name").GetString());
        Assert.False(schemes.TryGetProperty("UserRoleHeader", out _));

        // Only the Development demo user ID is documented; callers cannot choose a role.
        var requirement = spec.GetProperty("security").EnumerateArray().First();
        Assert.True(requirement.TryGetProperty("UserIdHeader", out _));
        Assert.False(requirement.TryGetProperty("UserRoleHeader", out _));
    }

    [Fact]
    public async Task PayEndpoint_HasRequiredIdempotencyKeyHeaderField_OtherEndpointsDoNot()
    {
        var spec = await GetSpecAsync();

        var pay = FindPath(spec, "/api/v1/payments").Value.GetProperty("post");
        var header = pay.GetProperty("parameters").EnumerateArray()
            .Single(p => p.GetProperty("name").GetString() == "Idempotency-Key");
        Assert.Equal("header", header.GetProperty("in").GetString());
        Assert.True(header.GetProperty("required").GetBoolean());

        var inquiry = FindPath(spec, "/api/v1/payments/inquiry").Value.GetProperty("post");
        var inquiryHasKey = inquiry.TryGetProperty("parameters", out var parameters) &&
                            parameters.EnumerateArray().Any(p => p.GetProperty("name").GetString() == "Idempotency-Key");
        Assert.False(inquiryHasKey);
    }
}
