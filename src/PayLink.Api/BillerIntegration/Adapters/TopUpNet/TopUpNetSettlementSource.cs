using System.Net;
using PayLink.Api.BillerIntegration.Common;
using PayLink.Api.BillerIntegration.Configuration;
using PayLink.Api.BillerIntegration.Reconciliation;

namespace PayLink.Api.BillerIntegration.Adapters.TopUpNet;

/// <summary>TopUpNet's settlement file (CSV, successful top-ups only): reference,topUpNetReference,phoneNumber,amount,completedAt.</summary>
public sealed class TopUpNetSettlementSource(IHttpClientFactory httpClientFactory, IBillerRegistry registry) : ISettlementSource
{
    public string BillerCode => TopUpNetAdapter.Code;

    public async Task<SettlementFile?> FetchAsync(DateOnly date, CancellationToken ct)
    {
        var client = httpClientFactory.CreateClient("biller-" + BillerCode);
        using var response = await client.GetAsync(new Uri(registry.Get(BillerCode).BaseUrl, $"api/v1/settlement?date={date:yyyy-MM-dd}"), ct);

        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();

        var csv = await response.Content.ReadAsStringAsync(ct);
        var entries = SettlementCsv.Rows(csv, 5)
            .Select(f => new SettlementEntry(f[0], f[1], SettlementCsv.Amount(f[3]), SettlementCsv.At(f[4])))
            .ToList();

        return new SettlementFile(BillerCode, date, $"topupnet-settlement-{date:yyyy-MM-dd}.csv", entries);
    }
}
