namespace FinancialApp.Core.Accounting;

public static class Money
{
    // PostgreSQL NUMERIC(14,2) rounds individual lines before storing them.
    public static bool FitsLedger(decimal value) =>
        value is >= -999_999_999_999.99m and <= 999_999_999_999.99m
        && decimal.Round(value, 2) == value;
}
