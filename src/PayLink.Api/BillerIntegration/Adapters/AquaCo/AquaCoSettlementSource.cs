using System.Net;
using PayLink.Api.BillerIntegration.Common;
using PayLink.Api.BillerIntegration.Configuration;
using PayLink.Api.BillerIntegration.Reconciliation;

namespace PayLink.Api.BillerIntegration.Adapters.AquaCo;

/// <summary>AquaCo's settlement file (CSV, amounts in EGP): transactionId,receiptNo,subscriberNo,amount,paidAt.</summary>
public sealed class AquaCoSettlementSource(IHttpClientFactory httpClientFactory, IBillerRegistry registry) : ISettlementSource
{
    public string BillerCode => AquaCoAdapter.Code;

    public async Task<SettlementFile?> FetchAsync(DateOnly date, CancellationToken ct)
    {
        var client = httpClientFactory.CreateClient("biller-" + BillerCode);
        using var response = await client.GetAsync(new Uri(registry.Get(BillerCode).BaseUrl, $"api/settlement?date={date:yyyy-MM-dd}"), ct);

        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();

        var csv = await response.Content.ReadAsStringAsync(ct);
        var entries = SettlementCsv.Rows(csv, 5)
            .Select(f => new SettlementEntry(f[0], f[1], SettlementCsv.Amount(f[3]), SettlementCsv.At(f[4])))
            .ToList();

        return new SettlementFile(BillerCode, date, $"aquaco-settlement-{date:yyyy-MM-dd}.csv", entries);
    }
}
