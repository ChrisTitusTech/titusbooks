using System.Net;
using System.Net.Http.Json;
using FinancialApp.Core.Accounting;
using FinancialApp.Core.Api;
using FinancialApp.Core.Application;
using FinancialApp.Desktop.ViewModels;
using FinancialApp.Desktop.Services;

namespace FinancialApp.Desktop.Tests;

public sealed class WorkspaceTests
{
    private static readonly DateOnly Date = new(2026, 6, 1);

    [Fact]
    public async Task ChartGroupsAndFiltersAccountsWithoutReorderingOtherPickers()
    {
        var company = Company();
        var rent = new AccountSummary(Guid.NewGuid(), company.Id, "Rent", "Expense", null, "USD", true);
        var card = rent with { Id = Guid.NewGuid(), Name = "Card", AccountType = "Liability" };
        var cash = rent with { Id = Guid.NewGuid(), Name = "Wallet", AccountType = "Asset", AccountSubtype = "Cash" };
        var ads = rent with { Id = Guid.NewGuid(), Name = "advertising", IsActive = false };
        var accounts = new[] { rent, card, cash, ads };
        using var client = Client(path => path.EndsWith("/accounts") ? Json(accounts) : Json(Array.Empty<AccountSummary>()));
        var model = new MainWindowViewModel(new AppSettings(), new TitusBooksApiClient(client))
            { SelectedOrganization = company };
        await model.LoadAccountsAsync();

        Assert.Equal(["Assets", "Wallet", "Liabilities", "Card", "Expenses", "advertising", "Rent"],
            model.ChartRows.Select(row => row.Name));
        Assert.Equal([1, 1, 2], model.ChartRows.Where(row => !row.IsAccount).Select(row => row.Count));
        Assert.Equal(accounts, model.Accounts);
        Assert.DoesNotContain(ads, model.ActiveAccounts);
        model.SelectedChartRow = model.ChartRows.Last();
        model.ChartSearch = " EXPENSE ";
        Assert.Equal(rent, model.SelectedAccount);
        model.ChartSearch = "cash";
        Assert.Null(model.SelectedAccount);
        Assert.Equal(cash, Assert.Single(model.ChartRows, row => row.IsAccount).Account);
        model.ChartSearch = "liability";
        Assert.Equal(card, Assert.Single(model.ChartRows, row => row.IsAccount).Account);
        model.SelectedOrganization = null;
        Assert.True(model.ChartEmpty);
        Assert.Empty(model.ChartSearch);
    }

    [Fact]
    public async Task InboxCategoriesGroupActiveAccountsAndPreserveSelectionAcrossReloads()
    {
        var company = Company();
        var rent = new AccountSummary(Guid.NewGuid(), company.Id, "Rent", "Expense", null, "USD", true);
        var supplies = rent with { Id = Guid.NewGuid(), Name = "advertising" };
        var checking = rent with { Id = Guid.NewGuid(), Name = "Checking", AccountType = "Asset" };
        var card = rent with { Id = Guid.NewGuid(), Name = "Card", AccountType = "Liability", IsActive = false };
        var cash = checking with { Id = Guid.NewGuid(), Name = "Cash", AccountSubtype = "Cash" };
        var wallet = checking with { Id = Guid.NewGuid(), Name = "Wallet", AccountSubtype = "PayPal" };
        var accounts = new[] { rent, card, checking, supplies, cash, wallet };
        using var client = Client(path => path.EndsWith("/accounts") ? Json(accounts) : Json(Array.Empty<AccountSummary>()));
        var model = new MainWindowViewModel(new AppSettings(), new TitusBooksApiClient(client))
            { SelectedOrganization = company };
        await model.LoadAccountsAsync();
        model.ChartSearch = "Checking";
        Assert.Equal(["Bank transfer", "Assets", "Cash", "Expenses", "advertising", "Rent"],
            model.ImportCategories.Select(row => row.Name));
        Assert.Equal([1, 2], model.ImportCategories.Where(row => !row.IsAccount).Select(row => row.Count));
        model.SelectedCategoryRow = model.ImportCategories.First();
        Assert.True(model.IsBankTransfer);
        model.SelectedCategoryRow = model.ImportCategories.Last();
        Assert.False(model.IsBankTransfer);
        Assert.DoesNotContain("other account", model.SelectionHint);
        Assert.Equal(rent, model.SelectedImportCategory);
        accounts[0] = rent with { Name = "Accommodation" };
        await model.LoadAccountsAsync();
        Assert.Equal(accounts[0], model.SelectedImportCategory);
        Assert.Equal(model.ImportCategories[4], model.SelectedCategoryRow);
        accounts[0] = rent with { IsActive = false };
        await model.LoadAccountsAsync();
        Assert.Null(model.SelectedImportCategory);
        Assert.Null(model.SelectedCategoryRow);
    }

    [Fact]
    public async Task ChartKeepsEditedAccountSelectedWhenItsSortPositionChanges()
    {
        var company = Company();
        var first = new AccountSummary(Guid.NewGuid(), company.Id, "Cash", "Asset", null, "USD", true);
        var added = first with { Id = Guid.NewGuid(), Name = "Wallet" };
        var renamed = added with { Name = "Bank" };
        var created = false;
        using var client = Client(path =>
        {
            if (path.EndsWith("/deactivate")) return Json(renamed with { IsActive = false });
            if (path.EndsWith($"/accounts/{added.Id}")) return Json(renamed);
            if (path.EndsWith("/accounts")) return created ? Json(added) : Json(new[] { first });
            return Json(Array.Empty<AccountSummary>());
        });
        var model = new MainWindowViewModel(new AppSettings(), new TitusBooksApiClient(client))
            { SelectedOrganization = company };
        await model.LoadAccountsAsync();
        created = true;
        model.NewAccountName = added.Name;
        model.SelectedAccountType = "Asset";
        await model.CreateAccountAsync();
        Assert.Equal(added, model.ChartRows.Last().Account);
        Assert.Equal(added, model.SelectedAccount);
        model.NewAccountName = renamed.Name;
        await model.RenameSelectedAccountAsync();
        Assert.Equal(renamed, model.ChartRows[1].Account);
        Assert.Equal(renamed, model.SelectedAccount);
        await model.DeactivateSelectedAccountAsync();
        Assert.False(model.ChartRows[1].Active);
        Assert.Equal(added.Id, model.SelectedAccount?.Id);
    }

    [Fact]
    public async Task BankTransferUsesDedicatedActionAndNeverCreatesARuleOrSpreadsToSimilarRows()
    {
        var company = Company();
        var checking = new AccountSummary(Guid.NewGuid(), company.Id, "Checking", "Asset", null, "USD", true);
        var wallet = checking with { Id = Guid.NewGuid(), Name = "PayPal Balance" };
        var expense = checking with { Id = Guid.NewGuid(), Name = "Supplies", AccountType = "Expense" };
        var bank = new ImportedTransactionSummary(Guid.NewGuid(), null, "Bank", null, null, "other",
            Date, "Example", -20, null, null, null, null, "USD", "pending", null, null, checking.Id);
        var transfers = 0;
        using var client = Client(path =>
        {
            if (path.EndsWith("/accounts")) return Json(new[] { checking, wallet, expense });
            if (path.EndsWith("/bank-transfer"))
            {
                transfers++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }
            if (path.EndsWith("/imports/transactions"))
                return Json(new[] { bank, bank with { Id = Guid.NewGuid(), Amount = 20, SourceAccountId = wallet.Id } });
            Assert.DoesNotContain("/categorize", path);
            Assert.DoesNotContain("/rule", path);
            return Json(Array.Empty<AccountSummary>());
        });
        var model = new MainWindowViewModel(new AppSettings(), new TitusBooksApiClient(client))
            { SelectedOrganization = company };
        await model.LoadAccountsAsync();
        await model.LoadImportedTransactionsAsync();
        model.ImportedTransactions[0].IsSelected = true;
        model.SelectedCategoryRow = model.ImportCategories.Single(a => a.Name == "Bank transfer");
        Assert.DoesNotContain(model.ImportCategories, row => row.Account == wallet || row.Account == checking);
        Assert.Equal(wallet, Assert.Single(model.TransferAccounts));
        await model.CreateRuleFromSelectedImportAsync();
        await model.CategorizeSelectedImportsAsync();
        Assert.Equal(0, transfers);
        model.OtherTransferAccount = wallet;
        await model.CategorizeSelectedImportsAsync();
        Assert.Equal(1, transfers);
        Assert.False(model.IsBankTransfer);
        model.ToggleAllImportsCommand.Execute(null);
        model.SelectedCategoryRow = model.ImportCategories.First();
        Assert.False(model.ShowOtherAccount);
        await model.CategorizeSelectedImportsAsync();
        Assert.Equal(2, transfers);
    }

    [Fact]
    public async Task RuleManagerShowsLinkedCountsAndInvalidatesPreviewWhenEdited()
    {
        var company = Company();
        var bank = Guid.NewGuid();
        var category = new AccountSummary(Guid.NewGuid(), company.Id, "Supplies", "Expense", null, "USD", true);
        var rule = new CategorizationRuleSummary(Guid.NewGuid(), company.Id, "Merchant", "similar_transaction",
            "equals", $"{bank}|USD|-1|other|4:B|nk|SHOP|WEST", category.Id, 10, true);
        var row = new ImportedTransactionSummary(Guid.NewGuid(), null, "B|nk", null, null, "other",
            Date, "Shop|West", -20, null, null, null, null, "USD", "pending", null, null, bank);
        using var client = Client(path =>
        {
            if (path.EndsWith("/accounts")) return Json(new[] { category });
            if (path.EndsWith("/categorization-rules")) return Json(new[] { rule });
            if (path.EndsWith("/preview")) return Json(new[] { row });
            return Json(new[] { row with { MatchedRuleId = rule.Id, Status = "posted" } });
        });
        var model = new RulesViewModel(company.Id, new TitusBooksApiClient(client), () => Task.CompletedTask);
        await model.RefreshAsync();
        Assert.Equal(1, Assert.Single(model.VisibleRules).Matches);
        Assert.False(model.CanDelete);
        Assert.Equal("SHOP|WEST", model.Editor.Value);
        Assert.Contains("B|nk", model.Editor.Scope);
        await model.PreviewMatchesAsync();
        Assert.True(model.CanApply);
        model.Editor.Value = "Different merchant";
        Assert.Empty(model.Preview);
        Assert.False(model.CanApply);
        await model.PreviewMatchesAsync();
        Assert.False(model.CanApply);
        model.Filter = "Disabled";
        Assert.Empty(model.VisibleRules);
        model.Filter = "All";
        model.Search = "Supplies";
        Assert.Single(model.VisibleRules);
        model.NewRuleCommand.Execute(null);
        model.Editor.Field = model.Editor.Fields.Single(f => f.Key == "amount");
        Assert.Equal("amount_equals", model.Editor.SelectedOperator?.Key);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreateRuleUsesCheckedOrHighlightedRowAndRefreshesPending(bool checkSecond)
    {
        var row = new ImportedTransactionSummary(Guid.NewGuid(), null, "Bank", null, null, "other",
            Date, "Example", -20, null, null, null, null, "USD", "pending", null, null, Guid.NewGuid());
        var second = row with { Id = Guid.NewGuid() };
        var saved = false;
        using var client = Client(path =>
        {
            if (path.EndsWith($"/transactions/{(checkSecond ? second : row).Id}/rule"))
            {
                saved = true;
                return Json(new CategorizeImportedTransactionsResult(2));
            }
            if (path.EndsWith("/imports/transactions"))
                return Json(saved ? Array.Empty<ImportedTransactionSummary>() : new[] { row, second });
            return Json(Array.Empty<AccountSummary>());
        });
        var model = Workspace(client, NavigationPage.Imports);
        await model.LoadImportedTransactionsAsync();
        model.SelectedImportCategory = new(Guid.NewGuid(), model.SelectedOrganization!.Id, "Office", "Expense", null, "USD", true);
        model.HighlightedImport = model.ImportedTransactions[0];
        model.ImportedTransactions[1].IsSelected = checkSecond;
        await model.CreateRuleFromSelectedImportCommand.ExecuteAsync(null);
        Assert.True(saved);
        Assert.Empty(model.ImportedTransactions);
        Assert.Null(model.HighlightedImport);
        Assert.Contains("Categorized 2 as Office", model.WorkspaceMessage);
    }

    [Fact]
    public async Task StartupShowsConnectionProgressAndReusesTheInitialRequest()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<OrganizationSummary>>();
        var requests = 0;
        using var client = Client(_ =>
        {
            requests++;
            return Json(Array.Empty<OrganizationSummary>());
        });
        var model = new MainWindowViewModel(new AppSettings(), new TitusBooksApiClient(client));
        var startup = model.InitializeAsync(pending.Task);
        Assert.True(model.IsConnecting);
        Assert.False(model.ShowCompanySetup);
        await model.LoadOrganizationsAsync();
        Assert.Equal(0, requests);

        pending.SetException(new HttpRequestException("Offline"));
        await startup;
        Assert.False(model.IsConnecting);
        Assert.True(model.ShowCompanySetup);
        Assert.Contains("Could not connect", model.WorkspaceMessage);

        await model.LoadOrganizationsAsync();
        Assert.Equal(1, requests);
        Assert.Contains("reachable", model.ApiHealthMessage);
        Assert.Contains("Create an organization", model.WorkspaceMessage);
    }

    [Fact]
    public async Task StartupShowsLoadingUntilCompanyFiguresArrive()
    {
        var report = new TaskCompletionSource<HttpResponseMessage>();
        using var client = Client(path => path.Contains("/reports/")
            ? report.Task : Json(Array.Empty<AccountSummary>()));
        var model = new MainWindowViewModel(new AppSettings(), new TitusBooksApiClient(client));
        await model.InitializeAsync(Task.FromResult<IReadOnlyList<OrganizationSummary>>([Company()]));
        Assert.False(model.ShowCompanySetup);
        Assert.True(model.HasCompany);
        Assert.False(model.DashboardReady);
        Assert.Contains("Loading", model.DashboardStatus);
        var ready = new TaskCompletionSource<bool>();
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.DashboardReady)) ready.TrySetResult(model.DashboardReady);
        };
        report.SetResult(Response(new ProfitAndLossReportSummary(Date, Date, [], [], 0, 0, 0)));
        Assert.True(await ready.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task FederalTaxEstimateUsesSettingsAfterNavigationAndClearsForNonUsdCompanies()
    {
        var company = Company();
        var taxAccount = new AccountSummary(Guid.NewGuid(), company.Id, "Federal Income Tax Payments", "Equity", null, "USD", true);
        var salesTax = taxAccount with { Id = Guid.NewGuid(), Name = "Sales Tax Payable", AccountType = "Liability" };
        using var client = Client(path =>
        {
            if (path.Contains("/reports/"))
            {
                return Json(new ProfitAndLossReportSummary(Date, Date, [], [], 70_000, 3_400, 66_600));
            }
            if (path.EndsWith("/accounts"))
            {
                return Json(new[] { taxAccount, salesTax });
            }
            if (path.EndsWith($"/accounts/{taxAccount.Id}/register"))
            {
                return Json(new[]
                {
                    new AccountRegisterEntrySummary(Guid.NewGuid(), new(2026, 4, 15), "Q1 IRS payment", 2_000m, 0m, "Checking"),
                    new AccountRegisterEntrySummary(Guid.NewGuid(), new(2026, 8, 15), "Q3 IRS payment", 2_500m, 0m, "Checking")
                });
            }
            return Json(Array.Empty<AccountRegisterEntrySummary>());
        });
        var model = new MainWindowViewModel(new AppSettings(), new TitusBooksApiClient(client))
        {
            CurrentPage = NavigationPage.Home,
            SelectedOrganization = company
        };
        await model.NavigateCommand.ExecuteAsync("Home");
        Assert.Equal(5_822m, model.EstimatedFederalTax?.Total);
        Assert.Equal(4_500m, model.DashboardEstimatedTaxPayments);
        Assert.Equal("2 payments recorded", model.EstimatedTaxPaymentsCaption);
        Assert.Equal(2, model.DashboardTaxPayments.Count);
        Assert.Equal("Remaining estimated tax", model.EstimatedTaxBalanceLabel);
        Assert.Equal(1_322m, model.EstimatedTaxBalance?.DisplayAmount);

        await model.NavigateCommand.ExecuteAsync("Setup");
        model.FilingStatus = MainWindowViewModel.FilingOptions.Single(option => option.Status == FederalFilingStatus.MarriedJoint);
        await model.NavigateCommand.ExecuteAsync("Home");
        Assert.Equal(3_632m, model.EstimatedFederalTax?.Total);
        Assert.Equal("Estimated overpayment", model.EstimatedTaxBalanceLabel);
        Assert.Equal(868m, model.EstimatedTaxBalance?.DisplayAmount);

        model.SelectedOrganization = Company() with { BaseCurrency = "CAD" };
        await model.NavigateCommand.ExecuteAsync("Home");
        Assert.True(model.DashboardReady);
        Assert.False(model.ShowFederalTaxEstimate);
        Assert.Null(model.EstimatedFederalTax);
        Assert.Equal(0m, model.DashboardEstimatedTaxPayments);
        Assert.Empty(model.DashboardTaxPayments);
    }

    [Fact]
    public async Task FederalFilingStatusLoadsFromSettingsAndPersistsChanges()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"titusbooks-desktop-tests-{Guid.NewGuid():N}");
        var filePath = Path.Combine(directory, "settings.json");

        try
        {
            var store = new UserSettingsStore(filePath);
            var settings = new AppSettings
            {
                Api = new ApiSettings { BaseUrl = "http://localhost:5000" },
                FederalFilingStatus = FederalFilingStatus.HeadOfHousehold
            };

            var model = new MainWindowViewModel(settings, userSettingsStore: store);
            Assert.Equal(FederalFilingStatus.HeadOfHousehold, model.FilingStatus.Status);

            var married = MainWindowViewModel.FilingOptions.Single(option => option.Status == FederalFilingStatus.MarriedJoint);
            model.FilingStatus = married;
            await model.SaveFilingStatusAsync(married.Status);

            var json = await File.ReadAllTextAsync(filePath);
            Assert.Contains("\"FederalFilingStatus\": \"MarriedJoint\"", json);
            Assert.Contains("\"BaseUrl\": \"http://localhost:5000\"", json);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task TransferReviewRequiresTwoCandidatesAndAllowsUndoFromOneSide()
    {
        var changes = 0;
        var paypal = new ImportedTransactionSummary(Guid.NewGuid(), null, "PayPal", "Bank Deposit to PP Account",
            "Pending", "transfer", Date, "Deposit", 20, null, null, null, null, "USD", "pending",
            null, null, Guid.NewGuid());
        var bank = paypal with { Id = Guid.NewGuid(), Amount = -20, Source = "Bank of America",
            SourceAccountId = Guid.NewGuid(), Kind = "other", SourceStatus = null };
        using var client = Client(path =>
        {
            if (path.EndsWith("/transfer"))
            {
                changes++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }

            if (!path.EndsWith("/imports/transactions")) return Json(Array.Empty<AccountSummary>());
            var matched = changes == 1;
            var state = matched ? "matched" : "possible";
            return Json(new[]
            {
                paypal with { Status = matched ? "categorized" : "pending", Transfer = new(state, "Checking", bank.Id) },
                bank with { Status = matched ? "duplicate" : "pending", Transfer = new(state, "PayPal", paypal.Id) }
            });
        });
        var model = Workspace(client, NavigationPage.Imports);
        await model.LoadImportedTransactionsAsync();
        var rows = model.ImportedTransactions;
        rows[0].IsSelected = true;
        Assert.True(model.ShowMatchTransfer);
        await model.MatchTransferCommand.ExecuteAsync(null);
        Assert.Equal(0, changes);
        rows[1].IsSelected = true;
        await model.MatchTransferCommand.ExecuteAsync(null);
        Assert.Equal("duplicate", rows[1].Status);
        rows[1].IsSelected = true;
        Assert.True(model.ShowUndoTransfer);
        await model.UndoTransferCommand.ExecuteAsync(null);
        Assert.Equal(2, changes);
        Assert.All(rows, row => Assert.Equal("pending", row.Status));
        Assert.False(model.ShowUndoTransfer);
    }

    [Fact]
    public async Task InboxFollowsCheckedSourcesWithoutChangingCsvSetup()
    {
        var company = Company();
        var bank = new AccountSummary(Guid.NewGuid(), company.Id, "Checking", "Asset", null, "USD", true);
        var wallet = bank with { Id = Guid.NewGuid(), Name = "PayPal Balance" };
        var row = new ImportedTransactionSummary(Guid.NewGuid(), null, "Bank", null, null, "other",
            Date, "Example", 20, null, null, null, null, "USD", "categorized", Guid.NewGuid(), null, bank.Id);
        var imports = new[]
        {
            row,
            row with { Id = Guid.NewGuid(), SourceAccountId = wallet.Id, FeeAmount = 1 },
            row with { Id = Guid.NewGuid(), SourceAccountId = null }
        };
        var posts = 0;
        using var client = Client(path =>
        {
            if (path.EndsWith("/accounts")) return Json(new[] { bank, wallet });
            if (path.EndsWith("/post"))
            {
                posts++;
                return Json(new PostImportedTransactionsResult(2, []));
            }
            if (path.Contains("/imports/transactions")) return Json(imports);
            return Json(Array.Empty<AccountRegisterEntrySummary>());
        });
        var model = new MainWindowViewModel(new AppSettings(), new TitusBooksApiClient(client))
        {
            SelectedOrganization = company
        };
        await model.LoadAccountsAsync();
        await model.LoadImportedTransactionsAsync();
        model.SelectedImportPostingAccount = wallet;
        var rows = model.ImportedTransactions;
        rows[0].IsSelected = true;
        Assert.Equal("Checking", model.InboxPostingAccounts);
        rows[1].IsSelected = true;
        Assert.Equal("Checking, PayPal Balance", model.InboxPostingAccounts);
        Assert.Equal(wallet, model.SelectedImportPostingAccount);
        rows[2].IsSelected = true;
        await model.PostSelectedImportsAsync();
        Assert.Equal(0, posts);
        rows[2].IsSelected = false;
        await model.PostSelectedImportsAsync();
        Assert.Equal(1, posts);
        Assert.Equal("Select transactions", model.InboxPostingAccounts);
        rows[2].IsSelected = true;
        Assert.True(model.NeedsLegacyAccount);
        Assert.Null(model.LegacyPostingAccount);
    }

    [Fact]
    public async Task AsOfStatementsExcludeJournalFiltersAndChangingCompanyClearsAdjustment()
    {
        var company = Company();
        using var client = Client(path => path.Contains("/reports/")
            ? Json(new LedgerReport([], [], 40, 40))
            : Json(Array.Empty<AccountSummary>()));
        var model = new MainWindowViewModel(new AppSettings(), new TitusBooksApiClient(client))
        {
            CurrentPage = NavigationPage.Ledger,
            SelectedOrganization = company,
            LedgerStart = "invalid",
            LedgerEntryId = "invalid",
            LedgerType = "Trial Balance"
        };
        await model.RunLedgerAsync();
        Assert.Equal(40m, model.Ledger!.TotalCredits);
        model.AdjustmentRows[0].Debit = "75.30";
        model.PostingReason = "Example adjustment";
        model.SelectedOrganization = Company();

        Assert.Null(model.Ledger);
        Assert.Empty(model.PostingReason);
        Assert.All(model.AdjustmentRows, line => Assert.Empty(line.Debit));
    }

    [Fact]
    public async Task ChangingLedgerDateDiscardsPendingResponse()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        using var client = Client(path => path.Contains("/reports/") ? pending.Task : Json(Array.Empty<AccountSummary>()));
        var model = Workspace(client, NavigationPage.Ledger);
        var load = model.RunLedgerAsync();
        model.LedgerEnd = "2025-01-01";
        pending.SetResult(Response(new LedgerReport([], [], 99, 99)));
        await load;

        Assert.Null(model.Ledger);
    }

    [Fact]
    public async Task AccountRefreshDoesNotGuessPostingAccountAndChoosesDistinctTransferAccounts()
    {
        var company = Company();
        var bank = new AccountSummary(Guid.NewGuid(), company.Id, "Bank", "Asset", null, "USD", true);
        var savings = bank with { Id = Guid.NewGuid(), Name = "Savings" };
        var expense = bank with { Id = Guid.NewGuid(), Name = "Coffee", AccountType = "Expense" };
        using var client = Client(path => path.EndsWith("/accounts")
            ? Json(new[] { expense, bank, savings })
            : Json(Array.Empty<AccountRegisterEntrySummary>()));
        var model = new MainWindowViewModel(new AppSettings(), new TitusBooksApiClient(client))
        {
            CurrentPage = NavigationPage.Accounts,
            SelectedOrganization = company
        };
        await model.LoadAccountsAsync();
        model.SelectedTransactionType = "Transfer";

        Assert.Null(model.SelectedImportPostingAccount);
        Assert.Null(model.SelectedImportCategory);
        Assert.Equal(bank, model.SelectedFromAccount);
        Assert.Equal(savings, model.SelectedToAccount);
    }

    [Fact]
    public async Task ChangingReportDatesRemovesPreviouslyDisplayedFigures()
    {
        using var client = Client(path => path.Contains("/reports/")
            ? Json(new ProfitAndLossReportSummary(Date, Date, [new(Guid.NewGuid(), "Sales", 42m)], [], 42m, 0m, 42m))
            : Json(Array.Empty<AccountSummary>()));
        var model = Workspace(client, NavigationPage.Reports);
        await model.LoadReportAsync();
        Assert.True(model.ReportReady);
        Assert.Equal(42m, model.ReportResultAmount);

        model.ReportEndDate = "invalid";
        await model.LoadReportAsync();

        Assert.False(model.ReportReady);
        Assert.Empty(model.ReportRows);
        Assert.Equal(0m, model.ReportResultAmount);
    }

    [Fact]
    public async Task SwitchingCompanyDiscardsDelayedReportAndDraft()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        using var client = Client(path => path.Contains("/reports/") ? pending.Task : Json(Array.Empty<AccountSummary>()));
        var model = Workspace(client, NavigationPage.Reports);
        model.TransactionAmount = "42";
        var load = model.LoadReportAsync();

        model.SelectedOrganization = Company();
        pending.SetResult(Response(new ProfitAndLossReportSummary(
            Date, Date, [new(Guid.NewGuid(), "Sales", 42m)], [], 42m, 0m, 42m)));
        await load;

        Assert.Empty(model.ReportRows);
        Assert.Equal(0m, model.ReportResultAmount);
        Assert.Empty(model.TransactionAmount);
    }

    [Fact]
    public async Task SwitchingRegisterDiscardsPreviousAccountResponse()
    {
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        using var client = Client(path => path.EndsWith("/register") ? pending.Task : Json(Array.Empty<AccountSummary>()));
        var model = Workspace(client, NavigationPage.Transactions);
        model.SelectedRegisterAccount = Checking(model);
        var refresh = model.LoadRegisterAsync();
        model.SelectedRegisterAccount = null;
        pending.SetResult(Response(new[] { new AccountRegisterEntrySummary(Guid.NewGuid(), Date, "Old", 1, 0, "Sales") }));
        await refresh;

        Assert.Empty(model.RegisterEntries);
    }

    [Fact]
    public async Task ReconciliationRequiresFreshPreviewAfterSelectionOrAccountChanges()
    {
        var line = new ReconciliationTransactionSummary(Guid.NewGuid(), Guid.NewGuid(), Date, "Deposit", 10, 0, "Sales", false);
        using var client = Client(path => path.EndsWith("/preview")
            ? Json(new ReconciliationPreviewSummary(Guid.NewGuid(), Date, 0, 0, 0, [line]))
            : Json(Array.Empty<AccountSummary>()));
        var model = Workspace(client, NavigationPage.Accounts);
        model.SelectedReconciliationAccount = Checking(model);
        model.ReconciliationStatementEndBalance = "0";
        await model.LoadReconciliationAsync();
        Assert.True(model.CanCompleteReconciliation);

        Assert.Single(model.ReconciliationTransactions).IsCleared = true;
        Assert.False(model.CanCompleteReconciliation);
        model.SelectedReconciliationAccount = Checking(model);
        Assert.Empty(model.ReconciliationTransactions);
    }

    [Fact]
    public async Task ImportRequiresCurrentPreviewAndIgnoresDelayedResults()
    {
        var imports = 0;
        var accountId = Guid.NewGuid();
        var preview = new CsvImportPreviewSummary([], [new(2, Date, "Example", 10, "USD", null)], 1, 0, 0, accountId);
        var pending = new TaskCompletionSource<HttpResponseMessage>();
        using var client = Client(path =>
        {
            if (path.EndsWith("/headers")) return Json(new[] { "Date", "Description", "Amount", "Memo" });
            if (path.EndsWith("/preview")) return pending.Task.IsCompleted ? Json(preview) : pending.Task;
            if (path.EndsWith("/csv"))
            {
                imports++;
                return Json(new CsvImportResultSummary(Guid.NewGuid(), 1, 0, 0, 0, 0));
            }
            return Json(Array.Empty<AccountSummary>());
        });
        var model = new MainWindowViewModel(new AppSettings(), new TitusBooksApiClient(client), importFilePicker: new Picker())
        {
            CurrentPage = NavigationPage.Imports,
            SelectedOrganization = Company()
        };
        await model.ChooseImportFileAsync();
        await model.ImportCsvAsync();
        Assert.Equal(0, imports);
        await model.PreviewImportAsync();
        Assert.Contains("source account", model.WorkspaceMessage);
        model.SelectedImportPostingAccount = Checking(model) with { Id = accountId };
        var load = model.PreviewImportAsync();
        model.SelectedDescriptionColumn = "Memo";
        pending.SetResult(Response(preview));
        await load;
        Assert.Empty(model.ImportPreviewRows);
        Assert.False(model.ImportCsvCommand.CanExecute(null));

        await model.PreviewImportAsync();
        Assert.True(model.ImportCsvCommand.CanExecute(null));
        model.SelectedImportPostingAccount = Checking(model);
        Assert.False(model.ImportCsvCommand.CanExecute(null));
        await model.PreviewImportAsync();
        Assert.False(model.ImportCsvCommand.CanExecute(null));
        model.SelectedImportPostingAccount = Checking(model) with { Id = accountId };
        await model.PreviewImportAsync();
        model.DefaultImportCurrency = "CAD";
        Assert.False(model.ImportCsvCommand.CanExecute(null));
        await model.PreviewImportAsync();
        await model.ImportCsvAsync();
        Assert.Equal(1, imports);
        Assert.Equal("Pending", model.SelectedImportStatusFilter);
        Assert.False(model.ImportCsvCommand.CanExecute(null));
    }

    private sealed class Picker : IImportFilePicker
    {
        public Task<ImportFileContent?> PickCsvAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<ImportFileContent?>(new("test.csv", "Date,Description,Amount,Memo\n06/01/2026,Example,10,Example"));
    }

    private static OrganizationSummary Company() => new(Guid.NewGuid(), "Example", "USD", 1, "cash");

    private static AccountSummary Checking(MainWindowViewModel model) =>
        new(Guid.NewGuid(), model.SelectedOrganization!.Id, "Checking", "Asset", null, "USD", true);

    private static MainWindowViewModel Workspace(HttpClient client, NavigationPage page) =>
        new(new AppSettings(), new TitusBooksApiClient(client)) { CurrentPage = page, SelectedOrganization = Company() };

    private static HttpClient Client(Func<string, Task<HttpResponseMessage>> handle) =>
        new(new Handler(handle)) { BaseAddress = new Uri("http://localhost") };

    private static HttpResponseMessage Response<T>(T value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    private static Task<HttpResponseMessage> Json<T>(T value) => Task.FromResult(Response(value));

    private sealed class Handler(Func<string, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => handle(request.RequestUri!.AbsolutePath);
    }
}
