using System.Globalization;

namespace PayLink.Api.BillerIntegration.Common;

/// <summary>Reads the simple comma-separated settlement files. A malformed file throws, so reconciliation never works from half a file.</summary>
internal static class SettlementCsv
{
    /// <summary>The data rows (header skipped), each split into exactly <paramref name="columns"/> fields.</summary>
    public static IEnumerable<string[]> Rows(string csv, int columns)
    {
        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var line in lines.Skip(1))
        {
            var fields = line.Split(',');
            if (fields.Length != columns)
                throw new FormatException($"Settlement row has {fields.Length} columns, expected {columns}: '{line}'.");
            yield return fields;
        }
    }

    public static decimal Amount(string text) => decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture);

    public static DateTimeOffset At(string text) => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
}
