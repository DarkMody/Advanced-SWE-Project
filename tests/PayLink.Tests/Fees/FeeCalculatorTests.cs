using PayLink.Api.Modules.BillerCatalog;
using PayLink.Api.Modules.FeesAndCommissions;

namespace PayLink.Tests.Fees;

/// <summary>Fee rules of section 2.6, one test per rule (Strategy pattern).</summary>
public sealed class FeeCalculatorTests
{
    private static readonly FeeCalculator Calculator = FeeCalculator.CreateDefault();

    private static readonly FeeRule Fixed = new() { CalculationType = "Fixed", FixedAmount = 2.50m };
    private static readonly FeeRule Percentage = new() { CalculationType = "PercentageWithMin", PercentageRate = 0.015m, MinFeeAmount = 1.00m };
    private static readonly FeeRule Tiered = new() { CalculationType = "Tiered", TierThreshold = 200m, TierLowFee = 2m, TierHighFee = 4m };

    [Theory]
    [InlineData(5)]
    [InlineData(350)]
    [InlineData(10000)]
    public void Fixed_IsTheSameForEveryAmount(decimal amount) =>
        Assert.Equal(2.50m, Calculator.Calculate(Fixed, amount, promotionActive: false));

    [Theory]
    [InlineData(10, 1.00)]       // 0.15 is below the minimum of 1
    [InlineData(66.66, 1.00)]    // 0.9999 is still below the minimum
    [InlineData(100, 1.50)]
    [InlineData(333.33, 5.00)]   // 4.99995 rounds up
    [InlineData(1000, 15.00)]
    public void Percentage_IsOnePointFivePercentWithMinimumOne(decimal amount, decimal expected) =>
        Assert.Equal(expected, Calculator.Calculate(Percentage, amount, promotionActive: false));

    [Theory]
    [InlineData(5, 2.00)]
    [InlineData(200, 2.00)]      // "up to 200" includes 200
    [InlineData(200.01, 4.00)]
    [InlineData(10000, 4.00)]
    public void Tiered_SwitchesAfterTheThreshold(decimal amount, decimal expected) =>
        Assert.Equal(expected, Calculator.Calculate(Tiered, amount, promotionActive: false));

    [Theory]
    [InlineData("Fixed", 350)]
    [InlineData("PercentageWithMin", 350)]
    [InlineData("Tiered", 350)]
    public void ActivePromotion_MakesTheFeeZeroWhateverTheRule(string type, decimal amount)
    {
        var rule = new FeeRule { CalculationType = type, FixedAmount = 2.5m, PercentageRate = 0.015m, MinFeeAmount = 1m, TierThreshold = 200m, TierLowFee = 2m, TierHighFee = 4m };
        Assert.Equal(0m, Calculator.Calculate(rule, amount, promotionActive: true));
    }

    [Fact]
    public void RuleValues_AreReadFromTheRule_NotFromCode()
    {
        // An admin changes the fixed fee from 2.50 to 3.75: no code change is needed.
        var changed = Fixed with { FixedAmount = 3.75m };
        Assert.Equal(3.75m, Calculator.Calculate(changed, 100m, promotionActive: false));
    }

    [Fact]
    public void UnknownFeeType_IsRefusedInsteadOfCharging()
    {
        var rule = new FeeRule { CalculationType = "Surprise" };
        Assert.Throws<InvalidOperationException>(() => Calculator.Calculate(rule, 100m, promotionActive: false));
    }

    [Fact]
    public void ResultsAreExactDecimalsWithTwoPlaces()
    {
        var fee = Calculator.Calculate(Percentage, 123.45m, promotionActive: false); // 1.85175
        Assert.Equal(1.85m, fee);
        Assert.Equal(2, BitConverter.GetBytes(decimal.GetBits(fee)[3])[2]);
    }
}
