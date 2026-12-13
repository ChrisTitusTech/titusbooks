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
    private FilingOption filingStatus = FilingOptions[0];

    public sealed record FilingOption(string Label, FederalFilingStatus Status)
    {
        public override string ToString() => Label;
    }

    public static IReadOnlyList<FilingOption> FilingOptions { get; } =
    [
        new("Single", FederalFilingStatus.Single),
        new("Married filing jointly", FederalFilingStatus.MarriedJoint),
        new("Married filing separately", FederalFilingStatus.MarriedSeparate),
        new("Head of household", FederalFilingStatus.HeadOfHousehold),
        new("Qualifying surviving spouse", FederalFilingStatus.QualifyingSurvivingSpouse)
    ];

    public bool ShowFederalTaxEstimate => DashboardReady && SelectedOrganization?.BaseCurrency == "USD";

    public FederalTaxEstimate? EstimatedFederalTax => ShowFederalTaxEstimate && FilingStatus is not null
        ? FederalTaxEstimate.Calculate(dashboardYear, DashboardNetIncome, FilingStatus.Status)
        : null;

    private int dashboardLoadVersion;

    public ObservableCollection<AccountReportTotalSummary> DashboardIncomeSources { get; } = [];

    public ObservableCollection<AccountReportTotalSummary> DashboardExpenseCategories { get; } = [];

    private int dashboardYear = DateTime.Today.Year;

    public string DashboardPeriod => $"{dashboardYear} year to date";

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

            dashboardYear = report.EndDate.Year;
            OnPropertyChanged(nameof(DashboardPeriod));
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
