using System.Net;
using PayLink.Api.BillerIntegration.Configuration;
using PayLink.Api.BillerIntegration.Contracts;

namespace PayLink.Api.BillerIntegration.Gateway;

/// <summary>
/// Applies the rules that are the same for every biller: the timeout from the biller's settings, and turning
/// failures into outcomes. With money, anything ambiguous is "Unknown" (hold stays, re-query later); only a request
/// that certainly never reached the biller is "NotReached".
/// </summary>
public sealed class BillerGateway(
    IBillerAdapterFactory factory,
    IBillerRegistry registry,
    ILogger<BillerGateway> logger) : IBillerGateway
{
    public async Task<BillInquiryResult> InquireAsync(BillInquiryRequest request, CancellationToken ct = default)
    {
        var adapter = factory.Create(request.BillerCode);
        var settings = registry.Get(request.BillerCode);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(settings.Timeout);

        try
        {
            return await adapter.InquireAsync(request, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Inquiry to {Biller} timed out after {Timeout}", settings.Code, settings.Timeout);
            return BillInquiryResult.Unavailable("TIMEOUT", $"{settings.Code} did not answer within {settings.Timeout.TotalSeconds:0.##} s.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Inquiry to {Biller} failed", settings.Code);
            return BillInquiryResult.Unavailable("BILLER_ERROR", $"{settings.Code} could not be reached.");
        }
    }

    public async Task<BillerPaymentResult> PayAsync(BillerPaymentRequest request, CancellationToken ct = default)
    {
        var adapter = factory.Create(request.BillerCode);
        var settings = registry.Get(request.BillerCode);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(settings.Timeout);

        try
        {
            return await adapter.PayAsync(request, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Payment {Reference} to {Biller} timed out after {Timeout}", request.Reference, settings.Code, settings.Timeout);
            return BillerPaymentResult.Unknown("TIMEOUT", $"{settings.Code} did not answer within {settings.Timeout.TotalSeconds:0.##} s.");
        }
        catch (HttpRequestException ex) when (IsConnectionFailure(ex))
        {
            logger.LogWarning(ex, "Payment {Reference}: {Biller} could not be reached", request.Reference, settings.Code);
            return BillerPaymentResult.NotReached("BILLER_UNREACHABLE", $"{settings.Code} could not be reached.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Payment {Reference} to {Biller} ended in an error: outcome unknown", request.Reference, settings.Code);
            return BillerPaymentResult.Unknown("BILLER_ERROR", $"The result of the payment at {settings.Code} is not known.");
        }
    }

    public async Task<BillerPaymentResult> QueryStatusAsync(string billerCode, string reference, CancellationToken ct = default)
    {
        var adapter = factory.Create(billerCode);
        var settings = registry.Get(billerCode);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(settings.Timeout);

        try
        {
            return await adapter.QueryStatusAsync(reference, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return BillerPaymentResult.Unknown("TIMEOUT", $"{settings.Code} did not answer the status query in time.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Not being able to ask is not an answer: the payment stays Unknown and is asked about again.
            logger.LogWarning(ex, "Status query {Reference} to {Biller} failed", reference, settings.Code);
            return BillerPaymentResult.Unknown("BILLER_ERROR", $"{settings.Code} could not be asked about the payment.");
        }
    }

    // Only failures before the request was sent: after that we cannot know whether the biller processed it.
    private static bool IsConnectionFailure(HttpRequestException ex) =>
        ex.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError;
}
