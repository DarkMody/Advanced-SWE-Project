using PayLink.Api.BillerIntegration.Contracts;

namespace PayLink.Api.BillerIntegration.Configuration;

/// <summary>A biller's connection settings. They mirror the columns planned for the billers table (protocol, base_url, timeout_seconds).</summary>
public sealed record BillerSettings(
    string Code,
    string Protocol,
    Uri BaseUrl,
    TimeSpan Timeout,
    IReadOnlyDictionary<string, string> Extra);

/// <summary>Where biller settings come from. Today: configuration. Later: the billers table, without touching any adapter.</summary>
public interface IBillerRegistry
{
    /// <exception cref="UnknownBillerException">No settings for this code.</exception>
    /// <exception cref="BillerConfigurationException">The settings exist but are invalid.</exception>
    BillerSettings Get(string billerCode);
}
