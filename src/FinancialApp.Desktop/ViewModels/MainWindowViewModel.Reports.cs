using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FinancialApp.Core.Api;
using FinancialApp.Core.Application;
using FinancialApp.Desktop.Services;
using FinancialApp.Importers;

namespace FinancialApp.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    [ObservableProperty]
    private bool reportReady;

    [ObservableProperty]
    private string selectedReport = "Profit and Loss";

    [ObservableProperty]
    private string reportStartDate = new DateOnly(DateTime.Today.Year, 1, 1)
        .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [ObservableProperty]
    private string reportEndDate = DateOnly.FromDateTime(DateTime.Today)
        .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [ObservableProperty]
    private string reportPrimaryLabel = "Total income";

    [ObservableProperty]
    private decimal reportPrimaryAmount;

    [ObservableProperty]
    private string reportSecondaryLabel = "Total expenses";

    [ObservableProperty]
    private decimal reportSecondaryAmount;

    [ObservableProperty]
    private string reportResultLabel = "Net income";

    [ObservableProperty]
    private decimal reportResultAmount;

    private readonly IReportFileSaver? reportFileSaver;

    private int reportLoadVersion;

    public ObservableCollection<ReportDisplayRow> ReportRows { get; } = [];

    public IReadOnlyList<string> ReportTypes { get; } =
    [
        "Profit and Loss",
        "Expenses by Category",
        "Income by Source"
    ];

    [RelayCommand]
    public async Task LoadReportAsync()
    {
        if (!TryGetReportRequest(out var organizationId, out var startDate, out var endDate))
        {
            return;
        }

        ClearReport();
        var version = reportLoadVersion;
        try
        {
            switch (SelectedReport)
            {
                case "Expenses by Category":
                    var expenses = await apiClient!.GetExpensesByCategoryAsync(organizationId, startDate, endDate);
                    if (version != reportLoadVersion)
                    {
                        return;
                    }

                    DisplayBreakdown(expenses, "Expenses");
                    break;
                case "Income by Source":
                    var income = await apiClient!.GetIncomeBySourceAsync(organizationId, startDate, endDate);
                    if (version != reportLoadVersion)
                    {
                        return;
                    }

                    DisplayBreakdown(income, "Income");
                    break;
                default:
                    var report = await apiClient!.GetProfitAndLossAsync(organizationId, startDate, endDate);
                    if (version != reportLoadVersion)
                    {
                        return;
                    }

                    DisplayProfitAndLoss(report);
                    break;
            }

            ReportReady = true;
            WorkspaceMessage = ReportRows.Count == 0
                ? "The selected report has no activity for this date range."
                : $"{SelectedReport} loaded.";
        }
        catch (Exception exception) when (IsApiError(exception))
        {
            if (version == reportLoadVersion)
            {
                ShowError(exception);
            }
        }
    }

    [RelayCommand]
    public async Task ExportReportAsync()
    {
        if (!TryGetReportRequest(out var organizationId, out var startDate, out var endDate))
        {
            return;
        }

        if (reportFileSaver is null)
        {
            WorkspaceMessage = "Report file export is not available.";
            return;
        }

        try
        {
            var reportName = SelectedReport switch
            {
                "Expenses by Category" => "expenses-by-category",
                "Income by Source" => "income-by-source",
                _ => "profit-and-loss"
            };
            var csv = await apiClient!.GetReportCsvAsync(organizationId, reportName, startDate, endDate);
            var saved = await reportFileSaver.SaveAsync(
                $"{reportName}-{startDate:yyyy-MM-dd}-to-{endDate:yyyy-MM-dd}.csv",
                csv);

            WorkspaceMessage = saved ? "Report exported." : "Report export canceled.";
        }
        catch (Exception exception) when (IsApiError(exception) || exception is IOException)
        {
            ShowError(exception);
        }
    }

    private bool TryGetReportRequest(
        out Guid organizationId,
        out DateOnly startDate,
        out DateOnly endDate)
    {
        organizationId = SelectedOrganization?.Id ?? Guid.Empty;
        startDate = default;
        endDate = default;

        if (apiClient is null || SelectedOrganization is null)
        {
            WorkspaceMessage = "Select an organization first.";
            return false;
        }

        if (!DateOnly.TryParseExact(ReportStartDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out startDate)
            || !DateOnly.TryParseExact(ReportEndDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out endDate))
        {
            WorkspaceMessage = "Enter report dates as YYYY-MM-DD.";
            return false;
        }

        if (startDate > endDate)
        {
            WorkspaceMessage = "Report start date must be on or before end date.";
            return false;
        }

        return true;
    }

    private void DisplayProfitAndLoss(ProfitAndLossReportSummary report)
    {
        foreach (var account in report.Income)
        {
            ReportRows.Add(new ReportDisplayRow("Income", account.AccountName, account.Amount));
        }

        foreach (var account in report.Expenses)
        {
            ReportRows.Add(new ReportDisplayRow("Expense", account.AccountName, account.Amount));
        }

        ReportPrimaryLabel = "Total income";
        ReportPrimaryAmount = report.TotalIncome;
        ReportSecondaryLabel = "Total expenses";
        ReportSecondaryAmount = report.TotalExpenses;
        ReportResultLabel = "Net income";
        ReportResultAmount = report.NetIncome;
    }

    private void DisplayBreakdown(
        AccountBreakdownReportSummary report,
        string section)
    {
        foreach (var account in report.Accounts)
        {
            ReportRows.Add(new ReportDisplayRow(section, account.AccountName, account.Amount));
        }

        var largestAccount = report.Accounts.MaxBy(account => account.Amount);
        ReportPrimaryLabel = largestAccount is null ? "Largest account" : $"Largest: {largestAccount.AccountName}";
        ReportPrimaryAmount = largestAccount?.Amount ?? 0;
        ReportSecondaryLabel = "Average per account";
        ReportSecondaryAmount = report.Accounts.Count == 0 ? 0 : report.Total / report.Accounts.Count;
        ReportResultLabel = "Report total";
        ReportResultAmount = report.Total;
    }

    partial void OnSelectedReportChanged(string value) => ClearReport();

    partial void OnReportStartDateChanged(string value) => ClearReport();

    partial void OnReportEndDateChanged(string value) => ClearReport();

    private void ClearReport()
    {
        Interlocked.Increment(ref reportLoadVersion);
        ReportPrimaryLabel = "Total income";
        ReportSecondaryLabel = "Total expenses";
        ReportResultLabel = "Net income";
        ReportReady = false;
        ReportRows.Clear();
        ReportPrimaryAmount = 0;
        ReportSecondaryAmount = 0;
        ReportResultAmount = 0;
    }
}
