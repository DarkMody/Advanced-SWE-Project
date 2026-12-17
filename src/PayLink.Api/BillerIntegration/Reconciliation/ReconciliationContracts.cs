namespace PayLink.Api.BillerIntegration.Reconciliation;

/// <summary>One payment line in a biller's settlement file, in PayLink's terms (EGP).</summary>
public sealed record SettlementEntry(string PayLinkReference, string BillerReference, decimal Amount, DateTimeOffset At);

public sealed record SettlementFile(string BillerCode, DateOnly Date, string FileName, IReadOnlyList<SettlementEntry> Entries);

/// <summary>Gets and reads one biller's settlement file. One per biller, in the biller's adapter folder (it knows the file format).</summary>
public interface ISettlementSource
{
    string BillerCode { get; }

    /// <returns>The file, or null when the biller has none for that day. Throws when it cannot be fetched or read.</returns>
    Task<SettlementFile?> FetchAsync(DateOnly date, CancellationToken ct);
}

/// <summary>What Reconciliation needs to know about one PayLink payment. <see cref="Amount"/> is the amount sent to the biller (not the fee).</summary>
public sealed record PaymentSnapshot(string Reference, string BillerCode, string Status, decimal Amount, string? BillerReference);

/// <summary>PORT, implemented by the data layer.</summary>
public interface IReconciliationPaymentReader
{
    /// <summary>The payments to one biller created on this UTC day, in any state.</summary>
    Task<IReadOnlyList<PaymentSnapshot>> GetForDayAsync(string billerCode, DateOnly date, CancellationToken ct);
}

/// <summary>The values of <c>reconciliation_items.result</c>.</summary>
public static class ReconciliationResults
{
    public const string Matched = "MATCHED";
    public const string StatusMismatch = "STATUS_MISMATCH";
    public const string AmountMismatch = "AMOUNT_MISMATCH";
    public const string MissingInPayLink = "MISSING_IN_PAYLINK";
    public const string MissingInSettlement = "MISSING_IN_SETTLEMENT";
}

/// <summary>What reconciliation did about an item by itself.</summary>
public static class ReconciliationResolutions
{
    public const string None = "NONE";
    public const string AutoCompleted = "AUTO_COMPLETED"; // an Unknown payment was in the file: Completed
    public const string AutoFailed = "AUTO_FAILED";       // an Unknown payment was not in the file: Failed
}

public sealed record ReconciliationItem(
    Guid Id,
    string BillerCode,
    string? PaymentReference,
    string? BillerReference,
    decimal? SettlementAmount,
    decimal? PaylinkAmount,
    string? PaylinkStatus,
    string Result,
    string Resolution,
    bool IsReviewed = false,
    string? ReviewedBy = null,
    DateTimeOffset? ReviewedAt = null)
{
    /// <summary>A difference that nobody (neither reconciliation nor support) has dealt with yet.</summary>
    public bool NeedsReview => Result != ReconciliationResults.Matched && Resolution == ReconciliationResolutions.None && !IsReviewed;
}

/// <param name="FileReceived">false when the biller had no file or it could not be fetched; <paramref name="Error"/> says why. No payment is ever changed for such a biller.</param>
public sealed record ReconciliationBillerSummary(string BillerCode, bool FileReceived, string? FileName, int Entries, string? Error);

public sealed record ReconciliationReport(
    DateOnly Date,
    DateTimeOffset GeneratedAt,
    IReadOnlyList<ReconciliationBillerSummary> Billers,
    IReadOnlyList<ReconciliationItem> Items)
{
    public int Matched => Items.Count(i => i.Result == ReconciliationResults.Matched);

    public int AutoResolved => Items.Count(i => i.Resolution != ReconciliationResolutions.None);

    public int NeedsReview => Items.Count(i => i.NeedsReview);
}

/// <summary>PORT, implemented by the data layer: <c>settlement_files</c> and <c>reconciliation_items</c>.</summary>
public interface IReconciliationStore
{
    /// <summary>Saves a day's report, replacing an earlier run of the same day.</summary>
    Task SaveAsync(ReconciliationReport report, CancellationToken ct);

    Task<ReconciliationReport?> GetAsync(DateOnly date, CancellationToken ct);

    /// <returns>false when no item has this id.</returns>
    Task<bool> MarkReviewedAsync(Guid itemId, string reviewer, DateTimeOffset at, CancellationToken ct);
}
