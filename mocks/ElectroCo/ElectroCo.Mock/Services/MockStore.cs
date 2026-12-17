using System.Collections.Concurrent;
using ElectroCo.Mock.Models;
namespace ElectroCo.Mock.Services;
public sealed record RecordResult(RecordedPayment Payment,bool Created);
public sealed class MockStore(TimeProvider clock)
{
    private readonly ConcurrentDictionary<string,MockBill> _bills=new(SeedBills().ToDictionary(b=>b.MeterNumber));
    private readonly ConcurrentDictionary<string,RecordedPayment> _payments=new();
    public MockBill? FindBill(string meterNumber) => _bills.TryGetValue(meterNumber,out var bill) ? bill : null;
    public RecordResult RecordPayment(string reference,string meterNumber,decimal amount)
    {
        var candidate=new RecordedPayment(reference,NewElectroCoReference(),meterNumber,amount,clock.GetUtcNow());
        var stored=_payments.GetOrAdd(reference,candidate); return new RecordResult(stored,ReferenceEquals(stored,candidate));
    }
    public RecordedPayment? FindPayment(string reference) => _payments.TryGetValue(reference,out var payment) ? payment : null;
    public IReadOnlyList<RecordedPayment> GetPaymentsForDate(DateOnly date) => _payments.Values.Where(p=>DateOnly.FromDateTime(p.PaidAt.UtcDateTime)==date).OrderBy(p=>p.PaidAt).ThenBy(p=>p.Reference,StringComparer.Ordinal).ToList();
    public void Reset() => _payments.Clear();
    private static string NewElectroCoReference() => "EC-"+Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
    private static IEnumerable<MockBill> SeedBills() => [new("12345678","Sara Ahmed",350.00m,"BILL-202612-12345678"),new("23456789","Mona Ali",1200.50m,"BILL-202612-23456789"),new("34567890","Omar Samir",75.25m,"BILL-202612-34567890"),new("45678901","Laila Mostafa",0.00m,"BILL-202612-45678901")];
}
