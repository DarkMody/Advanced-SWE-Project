using System.Security.Cryptography;
using System.Text;

namespace ElectroCo.Mock.Services;

/// <summary>The key shared with PayLink. Set ELECTROCO_SIGNING_KEY; the default is for development only.</summary>
public sealed record SigningOptions(string Key)
{
    public const string DevelopmentKey = "electroco-dev-signing-key";
}

public enum SignatureCheck
{
    Valid,
    Missing,
    BadTimestamp,
    Expired,
    Mismatch
}

/// <summary>
/// API v2 request signing. Headers: <c>X-Timestamp</c> (Unix seconds) and <c>X-Signature</c> =
/// lowercase hex of HMAC-SHA256(key, "{timestamp}\n{METHOD}\n{path and query as sent}\n{body}").
/// A request older or newer than 5 minutes is rejected.
/// </summary>
public sealed class RequestSigner(SigningOptions options)
{
    public static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);

    public static string Compute(string key, string timestamp, string method, string pathAndQuery, string body)
    {
        var data = $"{timestamp}\n{method.ToUpperInvariant()}\n{pathAndQuery}\n{body}";
        return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes(data))).ToLowerInvariant();
    }

    public SignatureCheck Verify(string method, string pathAndQuery, string body, string? timestamp, string? signature, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(timestamp) || string.IsNullOrWhiteSpace(signature))
            return SignatureCheck.Missing;

        if (!long.TryParse(timestamp, out var seconds))
            return SignatureCheck.BadTimestamp;

        if ((now - DateTimeOffset.FromUnixTimeSeconds(seconds)).Duration() > Tolerance)
            return SignatureCheck.Expired;

        var expected = Encoding.UTF8.GetBytes(Compute(options.Key, timestamp, method, pathAndQuery, body));
        return CryptographicOperations.FixedTimeEquals(expected, Encoding.UTF8.GetBytes(signature.Trim().ToLowerInvariant()))
            ? SignatureCheck.Valid
            : SignatureCheck.Mismatch;
    }
}