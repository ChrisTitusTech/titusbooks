using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FinancialApp.Core.Api;
using FinancialApp.Desktop.Services;

namespace FinancialApp.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BreakdownReady))]
    private bool reportReady;

    public bool BreakdownReady => ReportReady && !IsProfitAndLoss;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProfitAndLoss))]
    [NotifyPropertyChangedFor(nameof(BreakdownReady))]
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

    public bool IsProfitAndLoss => SelectedReport == "Profit and Loss";

    [ObservableProperty]
    private bool compareLastYear;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportPdfCommand))]
    private ProfitAndLossStatement? statement;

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
    private void SetReportPeriod(string period)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var month = new DateOnly(today.Year, today.Month, 1);
        var start = period switch
        {
            "Previous" => month.AddMonths(-1),
            "Year" => new DateOnly(today.Year, 1, 1),
            _ => month
        };
        var end = period == "Previous" ? month.AddDays(-1) : today;
        ReportStartDate = start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        ReportEndDate = end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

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

                    ProfitAndLossReportSummary? previous = null;
                    if (CompareLastYear)
                    {
                        if (startDate.Year == 1)
                        {
                            WorkspaceMessage = "Choose a later start date to compare with last year.";
                            return;
                        }

                        previous = await apiClient.GetProfitAndLossAsync(organizationId, startDate.AddYears(-1), endDate.AddYears(-1));
                        if (version != reportLoadVersion)
                        {
                            return;
                        }
                    }

                    Statement = new ProfitAndLossStatement(SelectedOrganization!, report, previous);
                    DisplayProfitAndLoss(report);
                    break;
            }

            ReportReady = true;
            WorkspaceMessage = (Statement?.Empty ?? (ReportRows.Count == 0))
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

    private bool CanExportPdf => Statement is not null;

    [RelayCommand(CanExecute = nameof(CanExportPdf))]
    public async Task ExportPdfAsync()
    {
        if (Statement is not { } snapshot || reportFileSaver is null)
        {
            WorkspaceMessage = "Run Profit and Loss before exporting a PDF.";
            return;
        }

        try
        {
            var pdf = await Task.Run(() => ProfitAndLossPdf.Render(snapshot));
            if (Statement != snapshot)
            {
                return;
            }

            var report = snapshot.Current;
            var saved = await reportFileSaver.SavePdfAsync(
                $"profit-and-loss-{report.StartDate:yyyy-MM-dd}-to-{report.EndDate:yyyy-MM-dd}.pdf", pdf);
            WorkspaceMessage = saved ? "PDF exported." : "PDF export canceled.";
        }
        catch (Exception)
        {
            WorkspaceMessage = "Could not export the PDF. Check the destination and try again.";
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

    partial void OnCompareLastYearChanged(bool value) => ClearReport();

    partial void OnSelectedReportChanged(string value) => ClearReport();

    partial void OnReportStartDateChanged(string value) => ClearReport();

    partial void OnReportEndDateChanged(string value) => ClearReport();

    private void ClearReport()
    {
        Interlocked.Increment(ref reportLoadVersion);
        ReportPrimaryLabel = "Total income";
        ReportSecondaryLabel = "Total expenses";
        ReportResultLabel = "Net income";
        Statement = null;
        ReportReady = false;
        ReportRows.Clear();
        ReportPrimaryAmount = 0;
        ReportSecondaryAmount = 0;
        ReportResultAmount = 0;
    }
}
