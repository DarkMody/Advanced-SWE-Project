using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PayLink.Api.BillerIntegration.Configuration;
using PayLink.Api.BillerIntegration.Contracts;

namespace PayLink.Api.BillerIntegration.Adapters.ElectroCo;

/// <summary>ElectroCo (electricity): REST/JSON, answers at once. API v1, amounts in EGP.</summary>
public sealed class ElectroCoAdapter(IHttpClientFactory httpClientFactory, IBillerRegistry registry) : IBillerAdapter
{
    public const string Code = "ELECTROCO";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string BillerCode => Code;

    public async Task<BillInquiryResult> InquireAsync(BillInquiryRequest request, CancellationToken ct)
    {
        if (!request.Fields.TryGetValue(BillerFieldNames.MeterNumber, out var meter) || string.IsNullOrWhiteSpace(meter))
            return BillInquiryResult.Rejected("MISSING_FIELD", $"{BillerFieldNames.MeterNumber} is required.");

        using var response = await Client().GetAsync(Url($"api/v1/bills/{Uri.EscapeDataString(meter)}"), ct);

        switch (response.StatusCode)
        {
            case HttpStatusCode.OK:
                var bill = await ReadAsync<ElectroCoBill>(response, ct);
                return bill is null
                    ? BillInquiryResult.Unavailable("INVALID_RESPONSE", "ElectroCo sent an unreadable bill.")
                    : BillInquiryResult.Found(bill.AmountDue, bill.CustomerName, bill.BillId);

            case HttpStatusCode.NotFound:
                var notFound = await ReadAsync<ElectroCoError>(response, ct);
                return BillInquiryResult.NotFound(notFound?.ErrorCode ?? "METER_NOT_FOUND", notFound?.Message);

            case HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity:
                var rejected = await ReadAsync<ElectroCoError>(response, ct);
                return BillInquiryResult.Rejected(rejected?.ErrorCode, rejected?.Message);

            case HttpStatusCode.ServiceUnavailable:
                return BillInquiryResult.Unavailable("BILLER_UNAVAILABLE", "ElectroCo is unavailable.");

            default:
                return BillInquiryResult.Unavailable($"HTTP_{(int)response.StatusCode}", "ElectroCo answered with an unexpected status.");
        }
    }

    public async Task<BillerPaymentResult> PayAsync(BillerPaymentRequest request, CancellationToken ct)
    {
        // Nothing was sent, so this is a plain refusal.
        if (!request.Fields.TryGetValue(BillerFieldNames.MeterNumber, out var meter) || string.IsNullOrWhiteSpace(meter))
            return BillerPaymentResult.Refused("MISSING_FIELD", $"{BillerFieldNames.MeterNumber} is required.");

        var body = new ElectroCoPaymentRequest(request.Reference, meter, request.Amount);
        using var response = await Client().PostAsJsonAsync(Url("api/v1/payments"), body, Json, ct);

        switch (response.StatusCode)
        {
            case HttpStatusCode.OK:
                var result = await ReadAsync<ElectroCoPaymentResponse>(response, ct);
                if (result is null)
                    return BillerPaymentResult.Unknown("INVALID_RESPONSE", "ElectroCo sent an unreadable answer.");

                return result.Status switch
                {
                    "PAID" when !string.IsNullOrWhiteSpace(result.ElectroCoReference) =>
                        BillerPaymentResult.Confirmed(result.ElectroCoReference),
                    "REFUSED" => BillerPaymentResult.Refused(result.ErrorCode ?? "REFUSED", result.Message),
                    _ => BillerPaymentResult.Unknown("UNEXPECTED_STATUS", $"ElectroCo answered '{result.Status}'.")
                };

            case HttpStatusCode.BadRequest:
                // ElectroCo rejected the request itself: it did not process it.
                var invalid = await ReadAsync<ElectroCoError>(response, ct);
                return BillerPaymentResult.Refused(invalid?.ErrorCode ?? "INVALID_REQUEST", invalid?.Message);

            case HttpStatusCode.Conflict:
                // The reference is already used with other data: a PayLink bug. We cannot tell what happened, so do not guess.
                var conflict = await ReadAsync<ElectroCoError>(response, ct);
                return BillerPaymentResult.Unknown(conflict?.ErrorCode ?? "REFERENCE_CONFLICT", conflict?.Message);

            case HttpStatusCode.ServiceUnavailable:
                return BillerPaymentResult.NotReached("BILLER_UNAVAILABLE", "ElectroCo is unavailable.");

            default:
                return BillerPaymentResult.Unknown($"HTTP_{(int)response.StatusCode}", "ElectroCo answered with an unexpected status.");
        }
    }

    public async Task<BillerPaymentResult> QueryStatusAsync(string reference, CancellationToken ct)
    {
        using var response = await Client().GetAsync(Url($"api/v1/payments/{Uri.EscapeDataString(reference)}"), ct);

        switch (response.StatusCode)
        {
            case HttpStatusCode.OK:
                var result = await ReadAsync<ElectroCoPaymentResponse>(response, ct);
                return result is { Status: "PAID" } && !string.IsNullOrWhiteSpace(result.ElectroCoReference)
                    ? BillerPaymentResult.Confirmed(result.ElectroCoReference)
                    : BillerPaymentResult.Unknown("UNEXPECTED_STATUS", "ElectroCo's status answer could not be understood.");

            case HttpStatusCode.NotFound:
                return BillerPaymentResult.NotFound("NOT_FOUND", "ElectroCo has no record of this reference.");

            default:
                // 503, 5xx, anything else: we could not get an answer, so the payment stays Unknown.
                return BillerPaymentResult.Unknown($"HTTP_{(int)response.StatusCode}", "ElectroCo could not answer the status query.");
        }
    }

    private HttpClient Client() => httpClientFactory.CreateClient("biller-" + Code); // one client (and connection pool) per biller

    private Uri Url(string relative) => new(registry.Get(Code).BaseUrl, relative);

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
