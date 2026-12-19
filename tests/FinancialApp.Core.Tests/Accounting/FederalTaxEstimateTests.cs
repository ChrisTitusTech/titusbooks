using FinancialApp.Core.Accounting;

namespace FinancialApp.Core.Tests.Accounting;

public sealed class FederalTaxEstimateTests
{
    [Theory]
    [InlineData(-500)]
    [InlineData(0)]
    [InlineData(16_100)]
    public void NoTaxBelowOrAtStandardDeduction(int profit)
    {
        var estimate = FederalTaxEstimate.Calculate(2026, profit, FederalFilingStatus.Single)!;
        Assert.Equal(0m, estimate.TaxableIncome);
        Assert.Equal(0m, estimate.Total);
        Assert.Empty(estimate.Portions);
    }

    [Fact]
    public void OnlyTheExcessEntersTheNextBracket()
    {
        var estimate = FederalTaxEstimate.Calculate(2026, 66_500.25m, FederalFilingStatus.Single)!;
        Assert.Equal(50_400.25m, estimate.TaxableIncome);
        Assert.Equal(new FederalTaxPortion(10, 12_400m, 1_240m), estimate.Portions[0]);
        Assert.Equal(new FederalTaxPortion(12, 38_000m, 4_560m), estimate.Portions[1]);
        Assert.Equal(new FederalTaxPortion(22, 0.25m, 0.06m), estimate.Portions[2]);
        Assert.Equal(5_800.06m, estimate.Total);
    }

    [Theory]
    [InlineData(FederalFilingStatus.Single, 16_100, 640_600, 19_297_925)]
    [InlineData(FederalFilingStatus.MarriedSeparate, 16_100, 384_350, 10_329_175)]
    [InlineData(FederalFilingStatus.MarriedJoint, 32_200, 768_700, 20_658_350)]
    [InlineData(FederalFilingStatus.QualifyingSurvivingSpouse, 32_200, 768_700, 20_658_350)]
    [InlineData(FederalFilingStatus.HeadOfHousehold, 24_150, 640_600, 19_117_100)]
    public void TopBracketMatchesIrsBaseTaxPlusMarginalRate(
        FederalFilingStatus status, int deduction, int threshold, int baseTaxCents)
    {
        var estimate = FederalTaxEstimate.Calculate(2026, deduction + threshold + 100, status)!;
        Assert.Equal(deduction, estimate.StandardDeduction);
        Assert.Equal(baseTaxCents / 100m + 37m, estimate.Total);
        Assert.Equal(new FederalTaxPortion(37, 100, 37), estimate.Portions.Last());
    }

    [Theory]
    [InlineData(12_400, 1_240)]
    [InlineData(50_400, 5_800)]
    [InlineData(105_700, 17_966)]
    [InlineData(201_775, 41_024)]
    [InlineData(256_225, 58_448)]
    public void SingleBracketBoundariesMatchIrsSchedule(int taxable, int tax)
    {
        var estimate = FederalTaxEstimate.Calculate(2026, taxable + 16_100, FederalFilingStatus.Single)!;
        Assert.Equal(tax, estimate.Total);
        Assert.All(estimate.Portions, portion => Assert.True(portion.Income > 0));
    }

    [Fact]
    public void DoesNotReuseRatesForAnotherYear() =>
        Assert.Null(FederalTaxEstimate.Calculate(2027, 100_000, FederalFilingStatus.Single));

    [Theory]
    [InlineData("Federal Income Tax Payments", true)]
    [InlineData("  estimated tax payments  ", true)]
    [InlineData("Federal Estimated Tax Payments", true)]
    [InlineData("Estimated Federal Tax Payments", true)]
    [InlineData("IRS Estimated Tax Payments", true)]
    [InlineData("Taxes and Licenses", false)]
    [InlineData("Sales Tax Payable", false)]
    [InlineData("Shopify Sales Tax Reserve", false)]
    [InlineData("", false)]
    public void MatchesOnlyFederalEstimatedTaxPaymentAccounts(string accountName, bool expected) =>
        Assert.Equal(expected, FederalTaxPayments.IsPaymentAccount(accountName));

    [Fact]
    public void SummarizesPaymentsNetOfCreditsAndOrdersNewestFirst()
    {
        var summary = FederalTaxPayments.Summarize([
            FederalTaxPayment.FromRegisterLine(new(2026, 4, 15), "Q1 estimated payment", 5_000m, 0m),
            FederalTaxPayment.FromRegisterLine(new(2026, 6, 15), "Zero entry", 0m, 0m),
            FederalTaxPayment.FromRegisterLine(new(2026, 9, 15), "Q3 estimated payment", 7_500m, 0m),
            FederalTaxPayment.FromRegisterLine(new(2026, 10, 1), "IRS adjustment credit", 0m, 500m)
        ]);

        Assert.Equal(12_000m, summary.TotalPaid);
        Assert.Equal(3, summary.Payments.Count);
        Assert.Equal(new DateOnly(2026, 10, 1), summary.Payments[0].Date);
        Assert.Equal(-500m, summary.Payments[0].Amount);
        Assert.Equal(new DateOnly(2026, 9, 15), summary.Payments[1].Date);
        Assert.Equal(new DateOnly(2026, 4, 15), summary.Payments[2].Date);
    }

    [Fact]
    public void BalanceAfterCalculatesRemainingOrOverpayment()
    {
        var estimate = FederalTaxEstimate.Calculate(2026, 66_600m, FederalFilingStatus.Single)!;
        Assert.Equal(5_822m, estimate.Total);

        var remaining = estimate.BalanceAfter(2_000m);
        Assert.False(remaining.IsOverpaid);
        Assert.Equal(3_822m, remaining.Remaining);
        Assert.Equal(0m, remaining.Overpayment);
        Assert.Equal(3_822m, remaining.DisplayAmount);

        var overpaid = estimate.BalanceAfter(6_500m);
        Assert.True(overpaid.IsOverpaid);
        Assert.Equal(0m, overpaid.Remaining);
        Assert.Equal(678m, overpaid.Overpayment);
        Assert.Equal(678m, overpaid.DisplayAmount);
    }
}
