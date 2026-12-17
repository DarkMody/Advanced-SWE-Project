using ElectroCo.Mock.Models;
namespace ElectroCo.Mock.Dtos;
public sealed record BillInquiryResponse(string MeterNumber,string CustomerName,decimal AmountDue,string Currency,string BillId);
public sealed record PaymentRequest(string? Reference,string? MeterNumber,decimal? Amount);
public sealed record PaymentResponse(string Status,string? ElectroCoReference,DateTimeOffset? PaidAt,string? ErrorCode,string? Message)
{
    public static PaymentResponse Paid(RecordedPayment p) => new(PaymentStatuses.Paid,p.ElectroCoReference,p.PaidAt,null,null);
    public static PaymentResponse Refused(string errorCode,string message) => new(PaymentStatuses.Refused,null,null,errorCode,message);
}
public sealed record ErrorResponse(string ErrorCode,string Message);
public sealed record MockConfigRequest(MockMode? Mode,int? DelayMs,string? ErrorCode,bool? RecordPaymentOnTimeout);
public sealed record MockConfigResponse(MockMode Mode,int DelayMs,string ErrorCode,bool RecordPaymentOnTimeout)
{
    public static MockConfigResponse From(MockSettings s) => new(s.Mode,s.DelayMs,s.ErrorCode,s.RecordPaymentOnTimeout);
}
