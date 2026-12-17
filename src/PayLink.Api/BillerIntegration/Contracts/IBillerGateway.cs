namespace PayLink.Api.BillerIntegration.Contracts;

/// <summary>
/// The only thing Payment Processing talks to. It picks the biller's adapter, applies the biller's timeout and turns
/// failures into outcomes, so callers never see HTTP, XML or exceptions from a biller.
/// </summary>
/// <exception cref="UnknownBillerException">The biller code has no configuration or no adapter (a setup error, not a biller failure).</exception>
public interface IBillerGateway
{
    Task<BillInquiryResult> InquireAsync(BillInquiryRequest request, CancellationToken ct = default);

    Task<BillerPaymentResult> PayAsync(BillerPaymentRequest request, CancellationToken ct = default);

    Task<BillerPaymentResult> QueryStatusAsync(string billerCode, string reference, CancellationToken ct = default);
}
