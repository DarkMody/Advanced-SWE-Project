namespace PayLink.Api.Shared;

/// <summary>
/// Represents the outcome of a domain or application operation without throwing for expected business rejections.
/// </summary>
public sealed record OperationResult<T>(bool IsSuccess, T? Value, string? ErrorCode, string? ErrorMessage, int HttpStatus = 200)
{
    public static OperationResult<T> Ok(T value, int httpStatus = 200) =>
        new(true, value, null, null, httpStatus);

    public static OperationResult<T> Fail(string errorCode, string errorMessage, int httpStatus = 400) =>
        new(false, default, errorCode, errorMessage, httpStatus);
}

public static class MaskingHelper
{
    /// <summary>
    /// Masks sensitive customer identifiers (phone numbers, meter numbers) for logs, audit, and support views.
    /// Example: "01001234567" -> "0100****567".
    /// </summary>
    public static string MaskIdentifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = value.Trim();
        if (trimmed.Length <= 4)
        {
            return new string('*', trimmed.Length);
        }

        if (trimmed.Length <= 7)
        {
            return string.Concat(trimmed.AsSpan(0, 2), new string('*', trimmed.Length - 4), trimmed.AsSpan(trimmed.Length - 2));
        }

        var prefixLen = trimmed.Length >= 10 ? 4 : Math.Min(4, trimmed.Length / 3);
        var suffixLen = 3;
        var maskLen = Math.Max(4, trimmed.Length - prefixLen - suffixLen);
        return string.Concat(trimmed.AsSpan(0, prefixLen), new string('*', maskLen), trimmed.AsSpan(trimmed.Length - suffixLen));
    }
}

public sealed record RequestActor(Guid? UserId, string Role, string ActorType)
{
    public static RequestActor System { get; } = new(null, "System", "System");
}
