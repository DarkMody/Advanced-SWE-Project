using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PayLink.Api.BillerIntegration.Configuration;
using PayLink.Api.BillerIntegration.Contracts;

namespace PayLink.Api.BillerIntegration.Adapters.TopUpNet;

/// <summary>
/// TopUpNet (mobile top-up): REST/JSON, asynchronous. It answers "accepted" at once (Pending) and calls PayLink's
/// callback URL later with the final result (see <see cref="TopUpNetCallbackController"/>).
/// Needs <c>Billers:TOPUPNET:Extra:CallbackUrl</c>: the URL TopUpNet can reach PayLink on.
/// </summary>
public sealed class TopUpNetAdapter(IHttpClientFactory httpClientFactory, IBillerRegistry registry) : IBillerAdapter
{
    public const string Code = "TOPUPNET";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string BillerCode => Code;

    /// <summary>A top-up has no bill to look up: the customer chooses the amount.</summary>
    public Task<BillInquiryResult> InquireAsync(BillInquiryRequest request, CancellationToken ct) =>
        Task.FromResult(BillInquiryResult.Rejected("INQUIRY_NOT_SUPPORTED", "TopUpNet has no bill inquiry: send the amount to top up."));

    public async Task<BillerPaymentResult> PayAsync(BillerPaymentRequest request, CancellationToken ct)
    {
        if (!request.Fields.TryGetValue(BillerFieldNames.PhoneNumber, out var phone) || string.IsNullOrWhiteSpace(phone))
            return BillerPaymentResult.Refused("MISSING_FIELD", $"{BillerFieldNames.PhoneNumber} is required.");

        var settings = registry.Get(Code);
        if (!settings.Extra.TryGetValue("CallbackUrl", out var callbackUrl) || string.IsNullOrWhiteSpace(callbackUrl))
            throw new BillerConfigurationException("Biller 'TOPUPNET': Extra:CallbackUrl is required (the URL TopUpNet calls with the result).");

        var body = new TopUpNetRequest(request.Reference, phone, request.Amount, callbackUrl);
        using var response = await Client().PostAsJsonAsync(new Uri(settings.BaseUrl, "api/v1/topups"), body, Json, ct);

        switch (response.StatusCode)
        {
            case HttpStatusCode.Accepted:
                var accepted = await ReadAsync<TopUpNetResponse>(response, ct);
                return accepted is { Status: "ACCEPTED" } && !string.IsNullOrWhiteSpace(accepted.TopUpNetReference)
                    ? BillerPaymentResult.Pending(accepted.TopUpNetReference)
                    : BillerPaymentResult.Unknown("INVALID_RESPONSE", "TopUpNet accepted without a reference.");

            case HttpStatusCode.OK:
                var answer = await ReadAsync<TopUpNetResponse>(response, ct);
                return answer is { Status: "REJECTED" }
                    ? BillerPaymentResult.Refused(answer.ErrorCode ?? "REJECTED", answer.Message)
                    : BillerPaymentResult.Unknown("UNEXPECTED_STATUS", $"TopUpNet answered '{answer?.Status}'.");

            case HttpStatusCode.BadRequest:
                var invalid = await ReadAsync<TopUpNetError>(response, ct);
                return BillerPaymentResult.Refused(invalid?.ErrorCode ?? "INVALID_REQUEST", invalid?.Message); // not processed

            case HttpStatusCode.Conflict:
                var conflict = await ReadAsync<TopUpNetError>(response, ct);
                return BillerPaymentResult.Unknown(conflict?.ErrorCode ?? "REFERENCE_CONFLICT", conflict?.Message);

            case HttpStatusCode.ServiceUnavailable:
                return BillerPaymentResult.NotReached("BILLER_UNAVAILABLE", "TopUpNet is unavailable.");

            default:
                return BillerPaymentResult.Unknown($"HTTP_{(int)response.StatusCode}", "TopUpNet answered with an unexpected status.");
        }
    }

    public async Task<BillerPaymentResult> QueryStatusAsync(string reference, CancellationToken ct)
    {
        using var response = await Client().GetAsync(
            new Uri(registry.Get(Code).BaseUrl, $"api/v1/topups/{Uri.EscapeDataString(reference)}"), ct);

        switch (response.StatusCode)
        {
            case HttpStatusCode.OK:
                var result = await ReadAsync<TopUpNetResponse>(response, ct);
                return result?.Status switch
                {
                    "ACCEPTED" => BillerPaymentResult.Pending(result.TopUpNetReference), // still waiting for the final result
                    "SUCCESS" => BillerPaymentResult.Confirmed(result.TopUpNetReference),
                    "FAILED" => BillerPaymentResult.Refused(result.Reason ?? "FAILED", $"TopUpNet reported the top-up as failed ({result.Reason})."),
                    _ => BillerPaymentResult.Unknown("UNEXPECTED_STATUS", "TopUpNet's status answer could not be understood.")
                };

            case HttpStatusCode.NotFound:
                return BillerPaymentResult.NotFound("NOT_FOUND", "TopUpNet has no record of this reference.");

            default:
                return BillerPaymentResult.Unknown($"HTTP_{(int)response.StatusCode}", "TopUpNet could not answer the status query.");
        }
    }

    private HttpClient Client() => httpClientFactory.CreateClient("biller-" + Code); // one client (and connection pool) per biller

    private static async Task<T?> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(Json, ct);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return default;
        }
    }
}
