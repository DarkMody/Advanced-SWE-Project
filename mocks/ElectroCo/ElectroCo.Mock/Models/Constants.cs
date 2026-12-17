namespace ElectroCo.Mock.Models;
public static class PaymentStatuses { public const string Paid="PAID"; public const string Refused="REFUSED"; }
public static class ErrorCodes
{
 public const string MeterNotFound="METER_NOT_FOUND"; public const string InvalidMeterNumber="INVALID_METER_NUMBER"; public const string InvalidAmount="INVALID_AMOUNT"; public const string InvalidRequest="INVALID_REQUEST"; public const string ReferenceConflict="REFERENCE_CONFLICT"; public const string NotFound="NOT_FOUND"; public const string ServiceUnavailable="SERVICE_UNAVAILABLE";
}
