using PayLink.Api.BillerIntegration.Contracts;
using PayLink.Api.BillerIntegration.Ports;

namespace PayLink.Api.BillerIntegration.Reconciliation;

/// <summary>
/// Compares each biller's settlement file with PayLink's own payments for a day and reports every difference (FR-26).
/// <list type="bullet">
/// <item><description>Unknown payment in the file (amount equal): completed here. Not in the file: failed here (section 2.5).</description></item>
/// <item><description>Anything else that differs, such as a payment PayLink has as Failed that the biller settled (hard case #7), is only flagged for support.</description></item>
/// <item><description>A biller whose file is missing or unreadable is reported and never causes a payment to change.</description></item>
/// </list>
/// </summary>
public sealed class ReconciliationService(
    IEnumerable<ISettlementSource> sources,
    IReconciliationPaymentReader payments,
    IPaymentOutcomeHandler outcomes,
    IReconciliationStore store,
    TimeProvider clock,
    ILogger<ReconciliationService> logger)
{
    public async Task<ReconciliationReport> RunAsync(DateOnly date, CancellationToken ct)
    {
        var summaries = new List<ReconciliationBillerSummary>();
        var items = new List<ReconciliationItem>();

        foreach (var source in sources.OrderBy(s => s.BillerCode, StringComparer.OrdinalIgnoreCase))
        {
            SettlementFile? file;
            try
            {
                file = await source.FetchAsync(date, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Settlement file of {Biller} for {Date} could not be fetched or read", source.BillerCode, date);
                summaries.Add(new(source.BillerCode, false, null, 0, "SETTLEMENT_FETCH_FAILED: " + ex.Message));
                continue;
            }

            if (file is null)
            {
                summaries.Add(new(source.BillerCode, false, null, 0, "NO_FILE"));
                continue;
            }

            var snapshots = (await payments.GetForDayAsync(source.BillerCode, date, ct)).ToDictionary(p => p.Reference);
            var seen = new HashSet<string>();

            foreach (var entry in file.Entries)
            {
                if (!seen.Add(entry.PayLinkReference))
                    continue; // the same payment listed twice: count it once

                items.Add(snapshots.TryGetValue(entry.PayLinkReference, out var payment)
                    ? await CompareEntryAsync(source.BillerCode, entry, payment, ct)
                    : Item(source.BillerCode, entry.PayLinkReference, entry.BillerReference, entry.Amount, null, null, ReconciliationResults.MissingInPayLink));
            }

            foreach (var payment in snapshots.Values.Where(p => !seen.Contains(p.Reference)))
            {
                var item = await CompareMissingAsync(source.BillerCode, payment, ct);
                if (item is not null)
                    items.Add(item);
            }

            summaries.Add(new(source.BillerCode, true, file.FileName, file.Entries.Count, null));
        }

        var report = new ReconciliationReport(date, clock.GetUtcNow(), summaries, items);
        await store.SaveAsync(report, ct);
        return report;
    }

    /// <summary>The biller settled it: compare with what PayLink has.</summary>
    private async Task<ReconciliationItem> CompareEntryAsync(string billerCode, SettlementEntry entry, PaymentSnapshot payment, CancellationToken ct)
    {
        ReconciliationItem Make(string result, string resolution = ReconciliationResolutions.None) =>
            Item(billerCode, payment.Reference, entry.BillerReference, entry.Amount, payment.Amount, payment.Status, result, resolution);

        if (entry.Amount != payment.Amount)
            return Make(ReconciliationResults.AmountMismatch); // never auto-resolved: money is involved

        if (payment.Status == PaymentStatuses.Completed)
            return Make(ReconciliationResults.Matched);

        if (payment.Status is PaymentStatuses.Unknown)
        {
            // The biller paid it and we were never told: complete it now.
            var applied = await outcomes.ApplyAsync(payment.Reference, BillerPaymentResult.Confirmed(entry.BillerReference), OutcomeSource.Reconciliation, ct);
            return Make(ReconciliationResults.StatusMismatch, applied == OutcomeApplication.Applied ? ReconciliationResolutions.AutoCompleted : ReconciliationResolutions.None);
        }

        // Failed, Rejected, Refunded, SentToBiller, ...: the biller says paid, PayLink disagrees. Support decides (hard case #7).
        return Make(ReconciliationResults.StatusMismatch);
    }

    /// <summary>PayLink has the payment, the biller's file does not list it.</summary>
    private async Task<ReconciliationItem?> CompareMissingAsync(string billerCode, PaymentSnapshot payment, CancellationToken ct)
    {
        ReconciliationItem Make(string resolution = ReconciliationResolutions.None) =>
            Item(billerCode, payment.Reference, payment.BillerReference, null, payment.Amount, payment.Status, ReconciliationResults.MissingInSettlement, resolution);

        switch (payment.Status)
        {
            case PaymentStatuses.Unknown:
                // "Reconciliation finds no payment" (section 2.5): the biller never received it.
                var applied = await outcomes.ApplyAsync(payment.Reference,
                    BillerPaymentResult.Refused("NOT_IN_SETTLEMENT", "The biller's settlement file does not list this payment."),
                    OutcomeSource.Reconciliation, ct);
                return Make(applied == OutcomeApplication.Applied ? ReconciliationResolutions.AutoFailed : ReconciliationResolutions.None);

            case PaymentStatuses.Completed or PaymentStatuses.SentToBiller:
                return Make(); // we think it was paid (or is in flight), the biller does not list it: support decides

            default:
                return null; // Failed, Rejected, Refunded, ...: correctly absent from the file
        }
    }

    private static ReconciliationItem Item(
        string billerCode, string? reference, string? billerReference, decimal? settlementAmount, decimal? paylinkAmount,
        string? paylinkStatus, string result, string resolution = ReconciliationResolutions.None) =>
        new(Guid.NewGuid(), billerCode, reference, billerReference, settlementAmount, paylinkAmount, paylinkStatus, result, resolution);
}
