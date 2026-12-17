namespace ElectroCo.Mock.Models;
/// <summary>A seeded bill. Amounts are in EGP (pounds) for API v1.</summary>
public sealed record MockBill(string MeterNumber,string CustomerName,decimal AmountDue,string BillId);
