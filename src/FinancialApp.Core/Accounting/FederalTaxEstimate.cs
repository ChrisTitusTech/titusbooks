namespace FinancialApp.Core.Accounting;

public static class FederalTaxEstimate
{
    public static decimal? Calculate(decimal netIncome, decimal? ratePercent)
    {
        if (ratePercent is null or < 0 or > 100)
        {
            return null;
        }

        return decimal.Round(Math.Max(0m, netIncome) * ratePercent.Value / 100m, 2, MidpointRounding.AwayFromZero);
    }
}
