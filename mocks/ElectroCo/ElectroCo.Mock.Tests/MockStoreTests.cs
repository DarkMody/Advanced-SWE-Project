using ElectroCo.Mock.Services;
namespace ElectroCo.Mock.Tests;
public class MockStoreTests
{
    private sealed class MutableClock(DateTimeOffset now) : TimeProvider { public DateTimeOffset Now { get; set; } = now; public override DateTimeOffset GetUtcNow() => Now; }
    private static MockStore NewStore(MutableClock? clock = null) => new(clock ?? new MutableClock(new DateTimeOffset(2026,12,11,10,0,0,TimeSpan.Zero)));
    [Fact] public void SeedData_ContainsTheExpectedMeters() { var store=NewStore(); Assert.Equal(350m,store.FindBill("12345678")!.AmountDue); Assert.Equal(0m,store.FindBill("45678901")!.AmountDue); Assert.Null(store.FindBill("99999999")); }
    [Fact] public void RecordPayment_FirstCall_Creates() { var store=NewStore(); var result=store.RecordPayment("PL-1","12345678",350m); Assert.True(result.Created); Assert.StartsWith("EC-",result.Payment.ElectroCoReference); Assert.Equal(result.Payment,store.FindPayment("PL-1")); }
    [Fact] public void RecordPayment_SameReference_ReturnsOriginal_AndDoesNotDuplicate() { var store=NewStore(); var first=store.RecordPayment("PL-1","12345678",350m); var second=store.RecordPayment("PL-1","12345678",350m); Assert.False(second.Created); Assert.Equal(first.Payment.ElectroCoReference,second.Payment.ElectroCoReference); Assert.Single(store.GetPaymentsForDate(new DateOnly(2026,12,11))); }
    [Fact] public void GetPaymentsForDate_FiltersByUtcDay() { var clock=new MutableClock(new DateTimeOffset(2026,12,10,23,59,0,TimeSpan.Zero)); var store=NewStore(clock); store.RecordPayment("PL-1","12345678",10m); clock.Now=new DateTimeOffset(2026,12,11,0,1,0,TimeSpan.Zero); store.RecordPayment("PL-2","12345678",20m); Assert.Equal(["PL-1"],store.GetPaymentsForDate(new DateOnly(2026,12,10)).Select(p=>p.Reference)); Assert.Equal(["PL-2"],store.GetPaymentsForDate(new DateOnly(2026,12,11)).Select(p=>p.Reference)); }
    [Fact] public void Reset_RemovesPayments() { var store=NewStore(); store.RecordPayment("PL-1","12345678",10m); store.Reset(); Assert.Null(store.FindPayment("PL-1")); }
}
