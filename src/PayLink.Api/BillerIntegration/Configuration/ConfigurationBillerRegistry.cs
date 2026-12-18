using System.Globalization;
using PayLink.Api.BillerIntegration.Contracts;

namespace PayLink.Api.BillerIntegration.Configuration;

/// <summary>
/// Reads settings from configuration, one section per biller code:
/// <code>
/// Billers:ELECTROCO:Protocol = REST_JSON
/// Billers:ELECTROCO:BaseUrl = http://electroco:8080
/// Billers:ELECTROCO:TimeoutSeconds = 10        (optional, default 10)
/// Billers:ELECTROCO:Extra:Anything = value     (optional)
/// </code>
/// Read on every call, so a configuration reload takes effect without a restart.
/// </summary>
public sealed class ConfigurationBillerRegistry(IConfiguration billers) : IBillerRegistry
{
    public const double DefaultTimeoutSeconds = 10;

    public BillerSettings Get(string billerCode)
    {
        var section = billers.GetSection(billerCode);
        if (!section.Exists())
            throw new UnknownBillerException(billerCode);

        var protocol = section["Protocol"];
        if (string.IsNullOrWhiteSpace(protocol))
            throw new BillerConfigurationException($"Biller '{billerCode}': Protocol is required.");

        var baseUrlText = section["BaseUrl"];
        if (!Uri.TryCreate(baseUrlText, UriKind.Absolute, out var baseUrl)
            || (baseUrl.Scheme != Uri.UriSchemeHttp && baseUrl.Scheme != Uri.UriSchemeHttps))
            throw new BillerConfigurationException($"Biller '{billerCode}': BaseUrl must be an absolute http(s) URL.");

        // A trailing slash keeps relative paths ("api/v1/...") under the base path.
        if (!baseUrl.AbsoluteUri.EndsWith('/'))
            baseUrl = new Uri(baseUrl.AbsoluteUri + "/");

        var timeoutText = section["TimeoutSeconds"];
        var timeoutSeconds = DefaultTimeoutSeconds;
        if (!string.IsNullOrWhiteSpace(timeoutText)
            && (!double.TryParse(timeoutText, NumberStyles.Float, CultureInfo.InvariantCulture, out timeoutSeconds) || timeoutSeconds <= 0))
            throw new BillerConfigurationException($"Biller '{billerCode}': TimeoutSeconds must be a number greater than 0.");

        var extra = section.GetSection("Extra").GetChildren().ToDictionary(c => c.Key, c => c.Value ?? "");

        return new BillerSettings(billerCode.ToUpperInvariant(), protocol, baseUrl, TimeSpan.FromSeconds(timeoutSeconds), extra);
    }
}
