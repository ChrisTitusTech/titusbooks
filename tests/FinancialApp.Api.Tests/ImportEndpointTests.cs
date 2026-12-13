using System.Net;
using System.Net.Http.Json;
using FinancialApp.Api.Accounting;
using FinancialApp.Api.Categorization;
using FinancialApp.Api.Imports;
using static FinancialApp.Api.Tests.EndpointTestSupport;

namespace FinancialApp.Api.Tests;

public sealed class ImportEndpointTests
{
    [Fact]
    public async Task CsvImport_ScopesReferenceIdsToAccountsAndRejectsForeignAccounts()
    {
        await using var factory = CreateFactory(new InMemoryRepositories());
        using var client = factory.CreateClient();
        var organization = await CreateOrganizationAsync(client);
        var other = await CreateOrganizationAsync(client);
        var checking = await CreateAccountAsync(client, organization, "Checking", "Asset");
        var card = await CreateAccountAsync(client, organization, "Card", "Liability");
        var foreign = await CreateAccountAsync(client, other, "Checking", "Asset");
        var path = $"/organizations/{organization}/imports/csv";
        var request = new CsvImportApiRequest(
            "Bank of America", "example.csv",
            "Date,Description,Amount,ID,Currency\n2026-01-10,Coffee,-5,123,USD\n2026-01-10,Meal,-12,456,CAD",
            new CsvColumnMappingRequest("Date", "Description", AmountColumn: "Amount",
                SourceTransactionIdColumn: "ID", CurrencyColumn: "Currency"),
            checking.Id);

        foreach (var invalid in new[] { Guid.Empty, foreign.Id })
        {
            var bad = request with { SourceAccountId = invalid };
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path + "/preview", bad)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, bad)).StatusCode);
        }

        foreach (var account in new[] { checking, card })
        {
            var scoped = request with { SourceAccountId = account.Id };
            var preview = await client.PostAsJsonAsync(path + "/preview", scoped);
            var parsed = await preview.Content.ReadFromJsonAsync<CsvImportPreviewResponse>();
            Assert.Equal(account.Id, parsed!.SourceAccountId);
            Assert.Equal(1, parsed.ErrorCount);
            var first = await client.PostAsJsonAsync(path, scoped);
            var result = await first.Content.ReadFromJsonAsync<CsvImportResultResponse>();
            Assert.Equal(1, result!.PendingCount);
            Assert.Equal(1, result.ErrorCount);
            var repeated = await client.PostAsJsonAsync(path, scoped);
            Assert.Equal(1, (await repeated.Content.ReadFromJsonAsync<CsvImportResultResponse>())!.DuplicateCount);
        }

        var rows = await client.GetFromJsonAsync<List<ImportedTransactionResponse>>(
            $"/organizations/{organization}/imports/transactions");
        Assert.Equal(2, rows!.Count);
        Assert.Contains(rows, row => row.SourceAccountId == checking.Id);
        Assert.Contains(rows, row => row.SourceAccountId == card.Id);
    }

    [Fact]
    public async Task CsvImport_PreviewsImportsAndDetectsDuplicates()
    {
        var repositories = new InMemoryRepositories();
        await using var factory = CreateFactory(repositories);
        using var client = factory.CreateClient();
        var organizationId = await CreateOrganizationAsync(client);
        var checking = await CreateAccountAsync(client, organizationId, "Checking", "Asset");
        var request = new CsvImportApiRequest(
            "Generic CSV",
            "fake.csv",
            """
            Date,Description,Amount,Balance
            2026-06-01,Office supplies,-42.00,958.00
            invalid,Bad date,10.00,968.00
            """,
            new CsvColumnMappingRequest(
                "Date",
                "Description",
                AmountColumn: "Amount",
                BalanceColumn: "Balance"), checking.Id);

        var previewResponse = await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/imports/csv/preview",
            request);
        var preview = await previewResponse.Content.ReadFromJsonAsync<CsvImportPreviewResponse>();
        var firstImportResponse = await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/imports/csv",
            request);
        var firstImport = await firstImportResponse.Content.ReadFromJsonAsync<CsvImportResultResponse>();
        var secondImportResponse = await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/imports/csv",
            request);
        var secondImport = await secondImportResponse.Content.ReadFromJsonAsync<CsvImportResultResponse>();
        var listResponse = await client.GetAsync(
            $"/organizations/{organizationId}/imports/transactions");
        var transactions = await listResponse.Content.ReadFromJsonAsync<List<ImportedTransactionResponse>>();

        Assert.Equal(HttpStatusCode.OK, previewResponse.StatusCode);
        Assert.NotNull(preview);
        Assert.Equal(1, preview.ValidCount);
        Assert.Equal(1, preview.ErrorCount);
        Assert.Equal(HttpStatusCode.OK, firstImportResponse.StatusCode);
        Assert.NotNull(firstImport);
        Assert.Equal(1, firstImport.PendingCount);
        Assert.Equal(1, firstImport.ErrorCount);
        Assert.Equal(0, firstImport.DuplicateCount);
        Assert.NotNull(secondImport);
        Assert.Equal(0, secondImport.PendingCount);
        Assert.Equal(1, secondImport.DuplicateCount);
        Assert.NotNull(transactions);
        var transaction = Assert.Single(transactions);
        Assert.Equal("pending", transaction.Status);
        Assert.Equal(-42m, transaction.Amount);
        Assert.Equal(958m, transaction.Balance);
    }

    [Fact]
    public async Task CsvHeaders_ReturnsHeaderNames()
    {
        var repositories = new InMemoryRepositories();
        await using var factory = CreateFactory(repositories);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/imports/csv/headers",
            new CsvHeadersRequest("Date,Description,Amount\n2026-06-01,Test,1.00"));
        var headers = await response.Content.ReadFromJsonAsync<List<string>>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["Date", "Description", "Amount"], headers);
    }

    [Fact]
    public async Task PayPalCsvImport_NormalizesCompletedBalanceTransactions()
    {
        var repositories = new InMemoryRepositories();
        await using var factory = CreateFactory(repositories);
        using var client = factory.CreateClient();
        var organizationId = await CreateOrganizationAsync(client);
        var checking = await CreateAccountAsync(client, organizationId, "Checking", "Asset");
        var request = new CsvImportApiRequest(
            "PayPal",
            "paypal.csv",
            """
            Date,Time,TimeZone,Name,Type,Status,Currency,Gross,Fee,Net,Transaction ID,Reference Txn ID,Balance Impact
            06/01/2026,10:15:30,CDT,Fake Customer,Express Checkout Payment,Completed,USD,100.00,-3.49,96.51,PAY-001,,Credit
            06/02/2026,11:00:00,CDT,Pending Customer,Express Checkout Payment,Pending,USD,12.00,0.00,12.00,PENDING-001,,Credit
            """,
            new CsvColumnMappingRequest(
                "Date",
                "Name",
                AmountColumn: "Net",
                SourceTransactionIdColumn: "Transaction ID",
                CurrencyColumn: "Currency"), checking.Id);

        var response = await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/imports/csv",
            request);
        var result = await response.Content.ReadFromJsonAsync<CsvImportResultResponse>();
        var transactions = await client.GetFromJsonAsync<List<ImportedTransactionResponse>>(
            $"/organizations/{organizationId}/imports/transactions");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(result);
        Assert.Equal(1, result.PendingCount);
        Assert.Equal(1, result.SkippedCount);
        var transaction = Assert.Single(transactions!);
        Assert.Equal("payment", transaction.Kind);
        Assert.Equal(100m, transaction.GrossAmount);
        Assert.Equal(3.49m, transaction.FeeAmount);
        Assert.Equal(96.51m, transaction.NetAmount);
    }

    [Fact]
    public async Task CategorizationRule_AppliesToFutureImports()
    {
        var repositories = new InMemoryRepositories();
        await using var factory = CreateFactory(repositories);
        using var client = factory.CreateClient();
        var organizationId = await CreateOrganizationAsync(client);
        var checking = await CreateAccountAsync(client, organizationId, "Checking", "Asset");
        var category = await CreateAccountAsync(
            client,
            organizationId,
            "Office Supplies",
            "Expense");

        var createRuleResponse = await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/categorization-rules",
            new CreateCategorizationRuleRequest(
                "Office purchases",
                "description",
                "contains",
                "office",
                category.Id,
                10));
        var rule = await createRuleResponse.Content.ReadFromJsonAsync<CategorizationRuleResponse>();
        Assert.Equal(organizationId, rule!.OrganizationId);
        var importResponse = await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/imports/csv",
            new CsvImportApiRequest(
                "Generic CSV",
                "fake.csv",
                "Date,Description,Amount\n2026-06-01,ACME OFFICE STORE,-42.00",
                new CsvColumnMappingRequest(
                    "Date",
                    "Description",
                    AmountColumn: "Amount"), checking.Id));
        var importResult = await importResponse.Content.ReadFromJsonAsync<CsvImportResultResponse>();
        var transactions = await client.GetFromJsonAsync<List<ImportedTransactionResponse>>(
            $"/organizations/{organizationId}/imports/transactions");

        Assert.Equal(HttpStatusCode.Created, createRuleResponse.StatusCode);
        Assert.NotNull(rule);
        Assert.Equal(HttpStatusCode.OK, importResponse.StatusCode);
        Assert.NotNull(importResult);
        Assert.Equal(0, importResult.PendingCount);
        Assert.Equal(1, importResult.CategorizedCount);
        var transaction = Assert.Single(transactions!);
        Assert.Equal("categorized", transaction.Status);
        Assert.Equal(category.Id, transaction.CategoryAccountId);
        Assert.Equal(rule.Id, transaction.MatchedRuleId);
    }

    [Fact]
    public async Task ImportInbox_CategorizesSelectedTransactionsAndFiltersByStatus()
    {
        var repositories = new InMemoryRepositories();
        await using var factory = CreateFactory(repositories);
        using var client = factory.CreateClient();
        var organizationId = await CreateOrganizationAsync(client);
        var checking = await CreateAccountAsync(client, organizationId, "Checking", "Asset");
        var category = await CreateAccountAsync(
            client,
            organizationId,
            "Office Supplies",
            "Expense");
        await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/imports/csv",
            new CsvImportApiRequest(
                "Generic CSV",
                "fake.csv",
                """
                Date,Description,Amount
                2026-06-01,Office store,-42.00
                2026-06-02,Coffee shop,-8.00
                """,
                new CsvColumnMappingRequest(
                    "Date",
                    "Description",
                    AmountColumn: "Amount"), checking.Id));
        var pending = await client.GetFromJsonAsync<List<ImportedTransactionResponse>>(
            $"/organizations/{organizationId}/imports/transactions?status=pending");

        var sameAccount = await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/imports/transactions/categorize",
            new CategorizeImportedTransactionsRequest([pending![0].Id], checking.Id));
        Assert.Equal(HttpStatusCode.BadRequest, sameAccount.StatusCode);
        Assert.Contains("posting account", await sameAccount.Content.ReadAsStringAsync());

        var categorizeResponse = await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/imports/transactions/categorize",
            new CategorizeImportedTransactionsRequest(
                [pending[0].Id, pending[1].Id],
                category.Id));
        var categorized = await client.GetFromJsonAsync<List<ImportedTransactionResponse>>(
            $"/organizations/{organizationId}/imports/transactions?status=categorized");
        var remainingPending = await client.GetFromJsonAsync<List<ImportedTransactionResponse>>(
            $"/organizations/{organizationId}/imports/transactions?status=pending");

        Assert.Equal(HttpStatusCode.OK, categorizeResponse.StatusCode);
        Assert.Equal(2, categorized!.Count);
        Assert.All(categorized, transaction =>
        {
            Assert.Equal(category.Id, transaction.CategoryAccountId);
            Assert.Null(transaction.MatchedRuleId);
        });
        Assert.Empty(remainingPending!);
    }

    [Fact]
    public async Task CategorizationCountsSimilarPendingRowsAndPreservesOtherCategories()
    {
        await using var factory = CreateFactory(new InMemoryRepositories());
        using var client = factory.CreateClient();
        var company = await CreateOrganizationAsync(client);
        var bank = await CreateAccountAsync(client, company, "Bank", "Asset");
        var old = await CreateAccountAsync(client, company, "Old", "Expense");
        var category = await CreateAccountAsync(client, company, "New", "Expense");
        var path = $"/organizations/{company}/imports";
        (await client.PostAsJsonAsync($"/organizations/{company}/categorization-rules",
            new CreateCategorizationRuleRequest("Prior classification", "amount", "amount_equals", "-10", old.Id, 10)))
            .EnsureSuccessStatusCode();
        var import = new CsvImportApiRequest("Generic CSV", "example.csv",
            "Date,Description,Amount\n2026-04-01,Example store,-10",
            new CsvColumnMappingRequest("Date", "Description", AmountColumn: "Amount"), bank.Id);
        (await client.PostAsJsonAsync(path + "/csv", import)).EnsureSuccessStatusCode();
        var original = Assert.Single((await client.GetFromJsonAsync<List<ImportedTransactionResponse>>(
            path + "/transactions"))!);
        Assert.Equal(old.Id, original.CategoryAccountId);
        (await client.PostAsJsonAsync(path + "/csv", import with
        {
            CsvContent = "Date,Description,Amount\n2026-05-01,example STORE,-30\n2026-05-02,Example Store,-15"
        })).EnsureSuccessStatusCode();
        var rows = await client.GetFromJsonAsync<List<ImportedTransactionResponse>>(path + "/transactions");
        var selected = rows!.Single(row => row.Amount == -30);
        var response = await client.PostAsJsonAsync(path + "/transactions/categorize",
            new CategorizeImportedTransactionsRequest([selected.Id], category.Id));
        var count = await response.Content.ReadFromJsonAsync<FinancialApp.Core.Api.CategorizeImportedTransactionsResult>();
        Assert.Equal(2, count!.CategorizedCount);
        var saved = await client.GetFromJsonAsync<List<ImportedTransactionResponse>>(path + "/transactions");
        Assert.All(saved!, row => Assert.Equal(row.Id == original.Id ? old.Id : category.Id, row.CategoryAccountId));
    }

    [Fact]
    public async Task ImportInbox_PostsSelectedTransactionsAndRemovesThemFromCategorizedInbox()
    {
        var repositories = new InMemoryRepositories();
        await using var factory = CreateFactory(repositories);
        using var client = factory.CreateClient();
        var organizationId = await CreateOrganizationAsync(client);
        var checking = await CreateAccountAsync(client, organizationId, "Checking", "Asset");
        var expense = await CreateAccountAsync(client, organizationId, "Office Supplies", "Expense");
        await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/imports/csv",
            new CsvImportApiRequest(
                "Generic CSV",
                "fake.csv",
                "Date,Description,Amount\n2026-06-01,Office store,-42.00",
                new CsvColumnMappingRequest(
                    "Date",
                    "Description",
                    AmountColumn: "Amount"), checking.Id));
        var pending = await client.GetFromJsonAsync<List<ImportedTransactionResponse>>(
            $"/organizations/{organizationId}/imports/transactions?status=pending");
        await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/imports/transactions/categorize",
            new CategorizeImportedTransactionsRequest([pending![0].Id], expense.Id));

        var response = await client.PostAsJsonAsync(
            $"/organizations/{organizationId}/imports/transactions/post",
            new PostImportedTransactionsRequest([pending[0].Id], checking.Id));
        var result = await response.Content.ReadFromJsonAsync<PostImportedTransactionsResponse>();
        var posted = await client.GetFromJsonAsync<List<ImportedTransactionResponse>>(
            $"/organizations/{organizationId}/imports/transactions?status=posted");
        var categorized = await client.GetFromJsonAsync<List<ImportedTransactionResponse>>(
            $"/organizations/{organizationId}/imports/transactions?status=categorized");
        var register = await client.GetFromJsonAsync<List<AccountRegisterEntryResponse>>(
            $"/organizations/{organizationId}/accounts/{checking.Id}/register");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(result);
        Assert.Equal(1, result.PostedCount);
        Assert.Single(posted!);
        Assert.Empty(categorized!);
        Assert.Equal(42m, Assert.Single(register!).Credit);
    }
}
