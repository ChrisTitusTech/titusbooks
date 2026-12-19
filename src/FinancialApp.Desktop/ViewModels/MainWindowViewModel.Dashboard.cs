using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using FinancialApp.Core.Accounting;
using FinancialApp.Core.Api;
using FinancialApp.Core.Application;

namespace FinancialApp.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(ShowFederalTaxEstimate),
        nameof(EstimatedFederalTax),
        nameof(EstimatedTaxBalance),
        nameof(EstimatedTaxBalanceLabel))]
    private bool dashboardReady;

    [ObservableProperty]
    private string dashboardStatus = "Loading company figures...";

    public IEnumerable<AccountRegisterEntrySummary> RecentEntries => RegisterEntries.Take(5);

    [ObservableProperty]
    private decimal dashboardIncome;

    [ObservableProperty]
    private decimal dashboardExpenses;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(EstimatedFederalTax),
        nameof(EstimatedTaxBalance),
        nameof(EstimatedTaxBalanceLabel))]
    private decimal dashboardNetIncome;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(EstimatedTaxBalance),
        nameof(EstimatedTaxBalanceLabel))]
    private decimal dashboardEstimatedTaxPayments;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(EstimatedFederalTax),
        nameof(EstimatedTaxBalance),
        nameof(EstimatedTaxBalanceLabel))]
    private FilingOption filingStatus = FilingOptions[0];

    private int filingStatusSaveVersion;

    partial void OnFilingStatusChanged(FilingOption value)
    {
        if (value is null || userSettingsStore is null)
        {
            return;
        }

        _ = SaveFilingStatusAsync(value.Status);
    }

    public async Task SaveFilingStatusAsync(FederalFilingStatus status)
    {
        if (userSettingsStore is null)
        {
            return;
        }

        var saveVersion = Interlocked.Increment(ref filingStatusSaveVersion);

        try
        {
            await userSettingsStore.SaveAsync(new DesktopUserSettings
            {
                Api = savedApiSettings,
                FederalFilingStatus = status,
            });
            if (saveVersion == filingStatusSaveVersion)
            {
                WorkspaceMessage = "Federal filing status saved.";
            }
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or IOException
            or UnauthorizedAccessException)
        {
            if (saveVersion == filingStatusSaveVersion)
            {
                ShowError(exception);
            }
        }
    }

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

    public FederalTaxBalance? EstimatedTaxBalance => EstimatedFederalTax?.BalanceAfter(DashboardEstimatedTaxPayments);

    public string EstimatedTaxBalanceLabel => EstimatedTaxBalance?.IsOverpaid == true
        ? "Estimated overpayment"
        : "Remaining estimated tax";

    public string EstimatedTaxPaymentsCaption => DashboardTaxPayments.Count switch
    {
        0 => "No payments recorded this year",
        1 => "1 payment recorded",
        var count => $"{count} payments recorded"
    };

    private int dashboardLoadVersion;

    public ObservableCollection<AccountReportTotalSummary> DashboardIncomeSources { get; } = [];

    public ObservableCollection<AccountReportTotalSummary> DashboardExpenseCategories { get; } = [];

    public ObservableCollection<FederalTaxPayment> DashboardTaxPayments { get; } = [];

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

            if (organization.BaseCurrency == "USD")
            {
                var accounts = await apiClient.ListAccountsAsync(organization.Id);
                if (loadVersion != dashboardLoadVersion)
                {
                    return;
                }

                var paymentEntries = new List<FederalTaxPayment>();
                foreach (var account in accounts.Where(account => FederalTaxPayments.IsPaymentAccount(account.Name)))
                {
                    var register = await apiClient.ListRegisterAsync(
                        organization.Id,
                        account.Id,
                        startDate,
                        endDate);
                    if (loadVersion != dashboardLoadVersion)
                    {
                        return;
                    }

                    paymentEntries.AddRange(register.Select(entry =>
                        FederalTaxPayment.FromRegisterLine(entry.EntryDate, entry.Memo, entry.Debit, entry.Credit)));
                }

                var paymentSummary = FederalTaxPayments.Summarize(paymentEntries);
                DashboardEstimatedTaxPayments = paymentSummary.TotalPaid;
                foreach (var payment in paymentSummary.Payments)
                {
                    DashboardTaxPayments.Add(payment);
                }

                OnPropertyChanged(nameof(EstimatedTaxPaymentsCaption));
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
        DashboardTaxPayments.Clear();
        DashboardIncome = 0;
        DashboardExpenses = 0;
        DashboardNetIncome = 0;
        DashboardEstimatedTaxPayments = 0;
        OnPropertyChanged(nameof(EstimatedTaxPaymentsCaption));
    }
}
