using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using PayLink.Api.BillerIntegration.Configuration;
using PayLink.Api.BillerIntegration.Contracts;

namespace PayLink.Api.BillerIntegration.Adapters.ElectroCo;

/// <summary>
/// ElectroCo (electricity): REST/JSON, answers at once. API v2: snake_case fields, amounts in piasters, every request
/// signed with <c>Billers:ELECTROCO:Extra:SigningKey</c>. PayLink works in EGP: the conversion happens here.
/// </summary>
public sealed class ElectroCoAdapter(IHttpClientFactory httpClientFactory, IBillerRegistry registry, TimeProvider clock) : IBillerAdapter
{
    public const string Code = "ELECTROCO";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string BillerCode => Code;

    public async Task<BillInquiryResult> InquireAsync(BillInquiryRequest request, CancellationToken ct)
    {
        if (!request.Fields.TryGetValue(BillerFieldNames.MeterNumber, out var meter) || string.IsNullOrWhiteSpace(meter))
            return BillInquiryResult.Rejected("MISSING_FIELD", $"{BillerFieldNames.MeterNumber} is required.");

        using var response = await SendAsync(HttpMethod.Get, $"api/v2/meters/{Uri.EscapeDataString(meter)}/bill", null, ct);

        switch (response.StatusCode)
        {
            case HttpStatusCode.OK:
                var bill = await ReadAsync<ElectroCoBill>(response, ct);
                return bill is null
                    ? BillInquiryResult.Unavailable("INVALID_RESPONSE", "ElectroCo sent an unreadable bill.")
                    : BillInquiryResult.Found(FromPiasters(bill.AmountDuePiasters), bill.HolderName, bill.BillRef);

            case HttpStatusCode.NotFound:
                var notFound = await ReadAsync<ElectroCoError>(response, ct);
                return BillInquiryResult.NotFound(notFound?.ErrorCode ?? "METER_UNKNOWN", notFound?.ErrorMessage);

            case HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity:
                var rejected = await ReadAsync<ElectroCoError>(response, ct);
                return BillInquiryResult.Rejected(rejected?.ErrorCode, rejected?.ErrorMessage);

            case HttpStatusCode.Unauthorized:
                return BillInquiryResult.Unavailable("INVALID_SIGNATURE", "ElectroCo rejected PayLink's request signature: check the signing key.");

            case HttpStatusCode.ServiceUnavailable:
                return BillInquiryResult.Unavailable("BILLER_UNAVAILABLE", "ElectroCo is unavailable.");

            default:
                return BillInquiryResult.Unavailable($"HTTP_{(int)response.StatusCode}", "ElectroCo answered with an unexpected status.");
        }
    }

    public async Task<BillerPaymentResult> PayAsync(BillerPaymentRequest request, CancellationToken ct)
    {
        // Nothing is sent in these two cases, so they are plain refusals.
        if (!request.Fields.TryGetValue(BillerFieldNames.MeterNumber, out var meter) || string.IsNullOrWhiteSpace(meter))
            return BillerPaymentResult.Refused("MISSING_FIELD", $"{BillerFieldNames.MeterNumber} is required.");

        if (decimal.Round(request.Amount, 2) != request.Amount || request.Amount <= 0)
            return BillerPaymentResult.Refused("INVALID_AMOUNT", "The amount must be greater than 0 with at most 2 decimals.");

        var body = JsonSerializer.Serialize(new ElectroCoPaymentRequest(request.Reference, meter, ToPiasters(request.Amount)), Json);
        using var response = await SendAsync(HttpMethod.Post, "api/v2/transactions", body, ct);

        switch (response.StatusCode)
        {
            case HttpStatusCode.OK:
                var result = await ReadAsync<ElectroCoPaymentResponse>(response, ct);
                if (result is null)
                    return BillerPaymentResult.Unknown("INVALID_RESPONSE", "ElectroCo sent an unreadable answer.");

                return result.Result switch
                {
                    "SUCCESS" when !string.IsNullOrWhiteSpace(result.TxId) => BillerPaymentResult.Confirmed(result.TxId),
                    "DECLINED" => BillerPaymentResult.Refused(result.ReasonCode ?? "DECLINED", result.Reason),
                    _ => BillerPaymentResult.Unknown("UNEXPECTED_STATUS", $"ElectroCo answered '{result.Result}'.")
                };

            case HttpStatusCode.BadRequest:
                // ElectroCo rejected the request itself: it did not process it.
                var invalid = await ReadAsync<ElectroCoError>(response, ct);
                return BillerPaymentResult.Refused(invalid?.ErrorCode ?? "INVALID_REQUEST", invalid?.ErrorMessage);

            case HttpStatusCode.Unauthorized:
                // Rejected before processing, so the payment did not happen. A setup error (signing key) that operations must fix.
                return BillerPaymentResult.Refused("INVALID_SIGNATURE", "ElectroCo rejected PayLink's request signature: check the signing key.");

            case HttpStatusCode.Conflict:
                // The reference is already used with other data: a PayLink bug. We cannot tell what happened, so do not guess.
                var conflict = await ReadAsync<ElectroCoError>(response, ct);
                return BillerPaymentResult.Unknown(conflict?.ErrorCode ?? "REFERENCE_CONFLICT", conflict?.ErrorMessage);

            case HttpStatusCode.ServiceUnavailable:
                return BillerPaymentResult.NotReached("BILLER_UNAVAILABLE", "ElectroCo is unavailable.");

            default:
                return BillerPaymentResult.Unknown($"HTTP_{(int)response.StatusCode}", "ElectroCo answered with an unexpected status.");
        }
    }

    public async Task<BillerPaymentResult> QueryStatusAsync(string reference, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, $"api/v2/transactions/{Uri.EscapeDataString(reference)}", null, ct);

        switch (response.StatusCode)
        {
            case HttpStatusCode.OK:
                var result = await ReadAsync<ElectroCoPaymentResponse>(response, ct);
                return result is { Result: "SUCCESS" } && !string.IsNullOrWhiteSpace(result.TxId)
                    ? BillerPaymentResult.Confirmed(result.TxId)
                    : BillerPaymentResult.Unknown("UNEXPECTED_STATUS", "ElectroCo's status answer could not be understood.");

            case HttpStatusCode.NotFound:
                return BillerPaymentResult.NotFound("TX_UNKNOWN", "ElectroCo has no record of this reference.");

            default:
                // 401, 503, 5xx, anything else: we could not get an answer, so the payment stays Unknown.
                return BillerPaymentResult.Unknown($"HTTP_{(int)response.StatusCode}", "ElectroCo could not answer the status query.");
        }
    }

    /// <summary>Builds, signs and sends one request to ElectroCo.</summary>
    internal static async Task<HttpResponseMessage> SendSignedAsync(
        HttpClient client, Uri baseUrl, string signingKey, TimeProvider clock, HttpMethod method, string relative, string? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, new Uri(baseUrl, relative));

        // The signature covers the path and query exactly as they are sent.
        var timestamp = clock.GetUtcNow().ToUnixTimeSeconds().ToString();
        request.Headers.Add("X-Timestamp", timestamp);
        request.Headers.Add("X-Signature", ElectroCoSigner.Sign(signingKey, timestamp, method.Method, request.RequestUri!.PathAndQuery, body ?? ""));
        if (body is not null)
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        return await client.SendAsync(request, ct);
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string relative, string? body, CancellationToken ct)
    {
        var settings = registry.Get(Code);
        if (!settings.Extra.TryGetValue("SigningKey", out var key) || string.IsNullOrWhiteSpace(key))
            throw new BillerConfigurationException("Biller 'ELECTROCO': Extra:SigningKey is required (ElectroCo API v2 signs every request).");

        return SendSignedAsync(httpClientFactory.CreateClient("biller-" + Code), settings.BaseUrl, key, clock, method, relative, body, ct);
    }

    private static long ToPiasters(decimal egp) => (long)(egp * 100m);

    private static decimal FromPiasters(long piasters) => piasters / 100m;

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
