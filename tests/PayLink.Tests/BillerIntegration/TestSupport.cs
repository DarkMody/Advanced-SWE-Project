using System.Net;
using System.Text;
using Microsoft.Extensions.Configuration;
using PayLink.Api.BillerIntegration.Configuration;
using PayLink.Api.BillerIntegration.Contracts;

namespace PayLink.Tests.BillerIntegration;

/// <summary>A fake HTTP server: records every request and answers with whatever the test says.</summary>
internal sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<(HttpMethod Method, string Url, string? Body)> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
        Requests.Add((request.Method, request.RequestUri!.ToString(), body));
        return respond(request);
    }
}

internal sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
}

internal static class Http
{
    public static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}

internal static class TestRegistry
{
    /// <summary>A registry with the given biller codes, all at http://{code}.test, with the given timeout.</summary>
    public static IBillerRegistry With(double timeoutSeconds, params string[] codes)
    {
        var settings = new Dictionary<string, string?>();
        foreach (var code in codes)
        {
            settings[$"{code}:Protocol"] = "REST_JSON";
            settings[$"{code}:BaseUrl"] = $"http://{code.ToLowerInvariant()}.test";
            settings[$"{code}:TimeoutSeconds"] = timeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return new ConfigurationBillerRegistry(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
    }
}

/// <summary>A biller adapter whose behaviour is set by the test.</summary>
internal sealed class FakeAdapter(
    string code,
    Func<CancellationToken, Task<BillerPaymentResult>>? pay = null,
    Func<CancellationToken, Task<BillInquiryResult>>? inquire = null,
    Func<CancellationToken, Task<BillerPaymentResult>>? query = null) : IBillerAdapter
{
    public int PayCalls { get; private set; }

    public string BillerCode => code;

    public Task<BillInquiryResult> InquireAsync(BillInquiryRequest request, CancellationToken ct) =>
        (inquire ?? (_ => Task.FromResult(BillInquiryResult.Found(1m, "x"))))(ct);

    public Task<BillerPaymentResult> PayAsync(BillerPaymentRequest request, CancellationToken ct)
    {
        PayCalls++;
        return (pay ?? (_ => Task.FromResult(BillerPaymentResult.Confirmed("REF"))))(ct);
    }

    public Task<BillerPaymentResult> QueryStatusAsync(string reference, CancellationToken ct) =>
        (query ?? (_ => Task.FromResult(BillerPaymentResult.Confirmed("REF"))))(ct);
}
