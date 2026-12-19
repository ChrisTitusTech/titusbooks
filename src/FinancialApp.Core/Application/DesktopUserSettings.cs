using FinancialApp.Core.Accounting;

namespace FinancialApp.Core.Application;

public sealed record DesktopUserSettings
{
    public ApiSettings Api { get; init; } = new();

    public FederalFilingStatus FederalFilingStatus { get; init; } = FederalFilingStatus.Single;
}
