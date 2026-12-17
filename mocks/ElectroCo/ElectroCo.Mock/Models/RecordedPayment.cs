namespace ElectroCo.Mock.Models;
/// <summary>A payment ElectroCo has accepted. This is what the status query and settlement file are built from.</summary>
public sealed record RecordedPayment(string Reference,string ElectroCoReference,string MeterNumber,decimal Amount,DateTimeOffset PaidAt);
