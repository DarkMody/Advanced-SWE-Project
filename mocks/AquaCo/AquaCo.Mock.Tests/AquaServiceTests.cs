using AquaCo.Mock.Models;
using AquaCo.Mock.Services;

namespace AquaCo.Mock.Tests;

public class AquaServiceTests
{
    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static AquaService NewService(MutableClock? clock = null) =>
        new(clock ?? new MutableClock(new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero)));

    [Fact]
    public void Inquire_KnownSubscriber_ReturnsBill()
    {
        var r = NewService().Inquire("7001001");

        Assert.Equal(ResultCodes.Ok, r.Code);
        Assert.Equal(180.75m, r.Bill!.BillAmount);
    }

    [Theory]
    [InlineData("7009999", ResultCodes.SubscriberNotFound)]
    [InlineData("abc", ResultCodes.InvalidRequest)]
    [InlineData(null, ResultCodes.InvalidRequest)]
    public void Inquire_Problems_ReturnAquaCoCodes(string? subscriber, string expectedCode)
    {
        Assert.Equal(expectedCode, NewService().Inquire(subscriber).Code);
    }

    [Fact]
    public void Pay_AboveBillAmount_IsRejected_AndNotRecorded()
    {
        var service = NewService();

        var r = service.Pay("T1", "7001001", "180.76");

        Assert.Equal(ResultCodes.AmountExceedsBill, r.Code);
        Assert.Equal(ResultCodes.TransactionNotFound, service.Status("T1").Code);
    }

    [Theory]
    [InlineData("180.75")]
    [InlineData("10")]
    public void Pay_UpToBillAmount_Succeeds(string amount)
    {
        var r = NewService().Pay("T1", "7001001", amount);

        Assert.Equal(ResultCodes.Ok, r.Code);
        Assert.StartsWith("AQ-R-", r.Payment!.ReceiptNo);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("abc")]
    [InlineData("10.123")]
    [InlineData(null)]
    public void Pay_InvalidAmount_IsRejected(string? amount)
    {
        Assert.Equal(ResultCodes.InvalidAmount, NewService().Pay("T1", "7001001", amount).Code);
    }

    [Fact]
    public void Pay_SubscriberWithNothingDue_AnyAmountIsAboveTheBill()
    {
        Assert.Equal(ResultCodes.AmountExceedsBill, NewService().Pay("T1", "7001004", "1").Code);
    }

    [Fact]
    public void Pay_SameTransactionTwice_ReturnsTheFirstResult()
    {
        var service = NewService();

        var first = service.Pay("T1", "7001001", "50");
        var second = service.Pay("T1", "7001001", "50.00");

        Assert.Equal(first.Payment!.ReceiptNo, second.Payment!.ReceiptNo);
        Assert.Single(service.GetPaymentsForDate(new DateOnly(2026, 12, 11)));
    }

    [Fact]
    public void Pay_SameTransactionDifferentAmount_IsDuplicateTransaction()
    {
        var service = NewService();
        service.Pay("T1", "7001001", "50");

        Assert.Equal(ResultCodes.DuplicateTransaction, service.Pay("T1", "7001001", "60").Code);
    }

    [Fact]
    public void GetPaymentsForDate_FiltersByUtcDay()
    {
        var clock = new MutableClock(new DateTimeOffset(2026, 12, 10, 23, 59, 0, TimeSpan.Zero));
        var service = NewService(clock);
        service.Pay("T1", "7001001", "10");
        clock.Now = new DateTimeOffset(2026, 12, 11, 0, 1, 0, TimeSpan.Zero);
        service.Pay("T2", "7001001", "10");

        Assert.Equal(["T1"], service.GetPaymentsForDate(new DateOnly(2026, 12, 10)).Select(p => p.TransactionId));
        Assert.Equal(["T2"], service.GetPaymentsForDate(new DateOnly(2026, 12, 11)).Select(p => p.TransactionId));
    }
}
