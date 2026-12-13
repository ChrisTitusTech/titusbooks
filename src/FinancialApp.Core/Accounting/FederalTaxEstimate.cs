namespace FinancialApp.Core.Accounting;

public enum FederalFilingStatus
{
    Single,
    MarriedJoint,
    MarriedSeparate,
    HeadOfHousehold,
    QualifyingSurvivingSpouse
}

public sealed record FederalTaxPortion(int RatePercent, decimal Income, decimal Tax);

public sealed record FederalTaxEstimate(
    decimal StandardDeduction,
    decimal TaxableIncome,
    decimal Total,
    IReadOnlyList<FederalTaxPortion> Portions)
{
    // IRS Rev. Proc. 2025-32, ordinary income schedules and basic standard deductions.
    // https://www.irs.gov/pub/irs-drop/rp-25-32.pdf
    public const int TaxYear = 2026;

    public static FederalTaxEstimate? Calculate(int year, decimal netIncome, FederalFilingStatus status)
    {
        if (year != TaxYear)
        {
            return null;
        }

        (decimal deduction, decimal[] ceilings) schedule = status switch
        {
            FederalFilingStatus.Single =>
                (16_100m, [12_400, 50_400, 105_700, 201_775, 256_225, 640_600]),
            FederalFilingStatus.MarriedSeparate =>
                (16_100m, [12_400, 50_400, 105_700, 201_775, 256_225, 384_350]),
            FederalFilingStatus.MarriedJoint or FederalFilingStatus.QualifyingSurvivingSpouse =>
                (32_200m, [24_800, 100_800, 211_400, 403_550, 512_450, 768_700]),
            FederalFilingStatus.HeadOfHousehold =>
                (24_150m, [17_700, 67_450, 105_700, 201_750, 256_200, 640_600]),
            _ => throw new ArgumentOutOfRangeException(nameof(status))
        };

        var (deduction, ceilings) = schedule;
        ReadOnlySpan<int> rates = [10, 12, 22, 24, 32, 35, 37];
        var taxable = Math.Max(0m, netIncome - deduction);
        var portions = new List<FederalTaxPortion>();
        decimal lower = 0;
        decimal total = 0;
        for (var i = 0; lower < taxable; i++)
        {
            var upper = i < ceilings.Length ? Math.Min(taxable, ceilings[i]) : taxable;
            var income = upper - lower;
            var tax = decimal.Round(income * rates[i] / 100m, 2, MidpointRounding.AwayFromZero);
            portions.Add(new FederalTaxPortion(rates[i], income, tax));
            total += tax;
            lower = upper;
        }

        return new FederalTaxEstimate(deduction, taxable, total, portions);
    }
}
