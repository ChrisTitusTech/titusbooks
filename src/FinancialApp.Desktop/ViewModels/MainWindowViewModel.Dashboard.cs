using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using FinancialApp.Core.Accounting;
using FinancialApp.Core.Api;

namespace FinancialApp.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFederalTaxEstimate), nameof(EstimatedFederalTax))]
    private bool dashboardReady;

    [ObservableProperty]
    private string dashboardStatus = "Loading company figures...";

    public IEnumerable<AccountRegisterEntrySummary> RecentEntries => RegisterEntries.Take(5);

    [ObservableProperty]
    private decimal dashboardIncome;

    [ObservableProperty]
    private decimal dashboardExpenses;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstimatedFederalTax))]
    private decimal dashboardNetIncome;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstimatedFederalTax))]
    private decimal? federalTaxRatePercent = 25m;

    public bool ShowFederalTaxEstimate => DashboardReady && SelectedOrganization?.BaseCurrency == "USD";

    public decimal? EstimatedFederalTax => ShowFederalTaxEstimate
        ? FederalTaxEstimate.Calculate(DashboardNetIncome, FederalTaxRatePercent)
        : null;

    private int dashboardLoadVersion;

    public ObservableCollection<AccountReportTotalSummary> DashboardIncomeSources { get; } = [];

    public ObservableCollection<AccountReportTotalSummary> DashboardExpenseCategories { get; } = [];

    public string DashboardPeriod => $"{DateTime.Today:yyyy} year to date";

    private async Task LoadDashboardAsync()
    {
        var organization = SelectedOrganization;
        var loadVersion = Interlocked.Increment(ref dashboardLoadVersion);
        ClearDashboard();
        if (apiClient is null || organization is null)
        {
            return;
        }

        try
        {
            var endDate = DateOnly.FromDateTime(DateTime.Today);
            var startDate = new DateOnly(endDate.Year, 1, 1);
            var report = await apiClient.GetProfitAndLossAsync(
                organization.Id,
                startDate,
                endDate);
            if (loadVersion != dashboardLoadVersion)
            {
                return;
            }

            DashboardIncome = report.TotalIncome;
            DashboardExpenses = report.TotalExpenses;
            DashboardNetIncome = report.NetIncome;

            foreach (var account in report.Income.OrderByDescending(account => account.Amount).Take(5))
            {
                DashboardIncomeSources.Add(account);
            }

            foreach (var account in report.Expenses.OrderByDescending(account => account.Amount).Take(5))
            {
                DashboardExpenseCategories.Add(account);
            }

            DashboardReady = true;
        }
        catch (Exception exception) when (IsApiError(exception))
        {
            if (loadVersion == dashboardLoadVersion)
            {
                DashboardStatus = "Company figures unavailable";
                ShowError(exception);
            }
        }
    }

    private void ClearDashboard()
    {
        DashboardStatus = "Loading company figures...";
        DashboardReady = false;
        DashboardIncomeSources.Clear();
        DashboardExpenseCategories.Clear();
        DashboardIncome = 0;
        DashboardExpenses = 0;
        DashboardNetIncome = 0;
    }
}
