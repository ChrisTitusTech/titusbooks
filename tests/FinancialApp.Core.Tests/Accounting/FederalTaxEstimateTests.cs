using FinancialApp.Core.Accounting;

namespace FinancialApp.Core.Tests.Accounting;

public sealed class FederalTaxEstimateTests
{
    [Fact]
    public void OnlyPositiveProfitProducesASetAside()
    {
        Assert.Equal(0m, FederalTaxEstimate.Calculate(-500m, 25m));
        Assert.Equal(0m, FederalTaxEstimate.Calculate(0m, 25m));
        Assert.Equal(1.01m, FederalTaxEstimate.Calculate(4.02m, 25m));
    }

    [Fact]
    public void MissingOrInvalidRateDoesNotProduceAnAmount()
    {
        Assert.Null(FederalTaxEstimate.Calculate(100m, null));
        Assert.Null(FederalTaxEstimate.Calculate(100m, -1m));
        Assert.Null(FederalTaxEstimate.Calculate(100m, 101m));
        Assert.Equal(0m, FederalTaxEstimate.Calculate(100m, 0m));
        Assert.Equal(100m, FederalTaxEstimate.Calculate(100m, 100m));
    }
}
