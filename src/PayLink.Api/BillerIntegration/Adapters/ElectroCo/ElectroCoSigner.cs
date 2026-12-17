using System.Security.Cryptography;
using System.Text;

namespace PayLink.Api.BillerIntegration.Adapters.ElectroCo;

/// <summary>
/// ElectroCo API v2 request signing. Every request carries <c>X-Timestamp</c> (Unix seconds) and <c>X-Signature</c> =
/// lowercase hex of HMAC-SHA256(key, "{timestamp}\n{METHOD}\n{path and query as sent}\n{body}").
/// </summary>
public static class ElectroCoSigner
{
    public static string Sign(string key, string timestamp, string method, string pathAndQuery, string body)
    {
        var data = $"{timestamp}\n{method.ToUpperInvariant()}\n{pathAndQuery}\n{body}";
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(data))).ToLowerInvariant();
    }
}
