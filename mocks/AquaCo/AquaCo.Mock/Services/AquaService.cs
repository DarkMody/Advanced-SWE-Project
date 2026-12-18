using System.Collections.Concurrent;
using System.Globalization;
using AquaCo.Mock.Models;

namespace AquaCo.Mock.Services;

public sealed record InquireResult(string Code, string Message, AquaBill? Bill);

public sealed record PayResult(string Code, string Message, AquaPayment? Payment);

public sealed record StatusResult(string Code, string Message, AquaPayment? Payment);

/// <summary>AquaCo's business rules and in-memory data. Thread-safe.</summary>
public sealed class AquaService(TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, AquaBill> _bills = new(
        SeedBills().ToDictionary(b => b.SubscriberNo));

    private readonly ConcurrentDictionary<string, AquaPayment> _payments = new();

    public InquireResult Inquire(string? subscriberNo)
    {
        if (!IsSubscriberNo(subscriberNo))
            return new(ResultCodes.InvalidRequest, "SubscriberNo must be exactly 7 digits.", null);

        return _bills.TryGetValue(subscriberNo!, out var bill)
            ? new(ResultCodes.Ok, "OK", bill)
            : new(ResultCodes.SubscriberNotFound, "Subscriber not found.", null);
    }

    public PayResult Pay(string? transactionId, string? subscriberNo, string? paidAmount)
    {
        if (string.IsNullOrWhiteSpace(transactionId))
            return new(ResultCodes.InvalidRequest, "TransactionId is required.", null);

        if (!IsSubscriberNo(subscriberNo))
            return new(ResultCodes.InvalidRequest, "SubscriberNo must be exactly 7 digits.", null);

        if (!decimal.TryParse(paidAmount, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount)
            || amount <= 0 || decimal.Round(amount, 2) != amount)
            return new(ResultCodes.InvalidAmount, "PaidAmount must be greater than 0 with at most 2 decimals.", null);

        if (!_bills.TryGetValue(subscriberNo!, out var bill))
            return new(ResultCodes.SubscriberNotFound, "Subscriber not found.", null);

        // AquaCo's rule: it rejects payments above the bill amount.
        if (amount > bill.BillAmount)
            return new(ResultCodes.AmountExceedsBill, $"PaidAmount {amount.ToString("F2", CultureInfo.InvariantCulture)} is above the bill amount {bill.BillAmount.ToString("F2", CultureInfo.InvariantCulture)}.", null);

        var candidate = new AquaPayment(transactionId, NewReceiptNo(), subscriberNo!, amount, clock.GetUtcNow());
        var stored = _payments.GetOrAdd(transactionId, candidate);

        // Same TransactionId and same content is a retry: answer with the first result.
        if (!ReferenceEquals(stored, candidate) && (stored.SubscriberNo != subscriberNo || stored.Amount != amount))
            return new(ResultCodes.DuplicateTransaction, "TransactionId was already used with different data.", null);

        return new(ResultCodes.Ok, "OK", stored);
    }

    public StatusResult Status(string? transactionId)
    {
        if (string.IsNullOrWhiteSpace(transactionId))
            return new(ResultCodes.InvalidRequest, "TransactionId is required.", null);

        return _payments.TryGetValue(transactionId, out var payment)
            ? new(ResultCodes.Ok, "OK", payment)
            : new(ResultCodes.TransactionNotFound, "Transaction not found.", null);
    }

    public IReadOnlyList<AquaPayment> GetPaymentsForDate(DateOnly date) =>
        _payments.Values
            .Where(p => DateOnly.FromDateTime(p.PaidAt.UtcDateTime) == date)
            .OrderBy(p => p.PaidAt)
            .ThenBy(p => p.TransactionId, StringComparer.Ordinal)
            .ToList();

    public void Reset() => _payments.Clear();

    private static bool IsSubscriberNo(string? value) =>
        value is { Length: 7 } && value.All(char.IsAsciiDigit);

    private static string NewReceiptNo() => "AQ-R-" + Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();

    private static IEnumerable<AquaBill> SeedBills() =>
    [
        new("7001001", "Hoda Fathy", 180.75m, "W-202612-7001001"),
        new("7001002", "Karim Adel", 95.00m, "W-202612-7001002"),
        new("7001003", "Nadia Ezzat", 420.00m, "W-202612-7001003"),
        new("7001004", "Tarek Nabil", 0.00m, "W-202612-7001004") // nothing due: any payment is above the bill
    ];
}
