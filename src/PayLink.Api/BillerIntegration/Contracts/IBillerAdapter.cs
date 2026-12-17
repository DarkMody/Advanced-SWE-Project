namespace PayLink.Api.BillerIntegration.Contracts;

/// <summary>
/// One adapter per biller. It hides the biller's protocol and format (JSON, SOAP XML, ...) and translates to and from
/// the protocol-free types in this namespace. An adapter does not apply timeouts or retries: the gateway does.
/// </summary>
public interface IBillerAdapter
{
    /// <summary>The code in <c>billers.code</c> this adapter serves, e.g. "ELECTROCO".</summary>
    string BillerCode { get; }

    Task<BillInquiryResult> InquireAsync(BillInquiryRequest request, CancellationToken ct);

    Task<BillerPaymentResult> PayAsync(BillerPaymentRequest request, CancellationToken ct);

    /// <summary>Asks the biller what happened to a payment (used to re-query an Unknown payment).</summary>
    Task<BillerPaymentResult> QueryStatusAsync(string reference, CancellationToken ct);
}
