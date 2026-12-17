using System.Globalization;
using System.Net;
using PayLink.Api.BillerIntegration.Common;
using PayLink.Api.BillerIntegration.Configuration;
using PayLink.Api.BillerIntegration.Contracts;
using PayLink.Api.BillerIntegration.Reconciliation;

namespace PayLink.Api.BillerIntegration.Adapters.ElectroCo;

/// <summary>ElectroCo's settlement file (API v2 CSV, amounts in piasters): client_ref,tx_id,meter_no,amount_piasters,processed_at.</summary>
public sealed class ElectroCoSettlementSource(IHttpClientFactory httpClientFactory, IBillerRegistry registry, TimeProvider clock) : ISettlementSource
{
    public string BillerCode => ElectroCoAdapter.Code;

    public async Task<SettlementFile?> FetchAsync(DateOnly date, CancellationToken ct)
    {
        var settings = registry.Get(BillerCode);
        if (!settings.Extra.TryGetValue("SigningKey", out var key) || string.IsNullOrWhiteSpace(key))
            throw new BillerConfigurationException("Biller 'ELECTROCO': Extra:SigningKey is required (ElectroCo API v2 signs every request).");

        using var response = await ElectroCoAdapter.SendSignedAsync(
            httpClientFactory.CreateClient("biller-" + BillerCode), settings.BaseUrl, key, clock,
            HttpMethod.Get, $"api/v2/settlement?date={date:yyyy-MM-dd}", null, ct);

        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();

        var csv = await response.Content.ReadAsStringAsync(ct);
        var entries = SettlementCsv.Rows(csv, 5)
            .Select(f => new SettlementEntry(f[0], f[1], long.Parse(f[3], CultureInfo.InvariantCulture) / 100m, SettlementCsv.At(f[4])))
            .ToList();

        return new SettlementFile(BillerCode, date, $"electroco-settlement-{date:yyyy-MM-dd}.csv", entries);
    }
}
