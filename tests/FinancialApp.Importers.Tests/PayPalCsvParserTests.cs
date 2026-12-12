using FinancialApp.Core.Imports;
using FinancialApp.Importers;

namespace FinancialApp.Importers.Tests;

public sealed class PayPalCsvParserTests
{
    [Fact]
    public void Parse_DoesNotStageFailedPayments()
    {
        var preview = CreateParser().Parse(CreateRequest(ReadFixture().Replace("Completed", "Failed")));
        Assert.DoesNotContain(preview.Rows, row => row.Transaction?.SourceTransactionId == "PAY-001");
    }

    [Fact]
    public void Parse_NormalizesCompletedPaymentsRefundsAndTransfers()
    {
        var preview = CreateParser().Parse(CreateRequest(ReadFixture()));

        Assert.Equal(3, preview.ValidCount);
        Assert.Equal(1, preview.ErrorCount);
        Assert.Equal(3, preview.SkippedCount);

        var sale = preview.Rows.Single(row =>
            row.Transaction?.SourceTransactionId == "PAY-001").Transaction!;
        Assert.Equal(ImportedTransactionKind.Payment, sale.Kind);
        Assert.Equal(100m, sale.GrossAmount);
        Assert.Equal(3.49m, sale.FeeAmount);
        Assert.Equal(96.51m, sale.NetAmount);
        Assert.Equal(new TimeOnly(10, 15, 30), sale.PostedTime);

        var refund = preview.Rows.Single(row =>
            row.Transaction?.SourceTransactionId == "REF-001").Transaction!;
        Assert.Equal(ImportedTransactionKind.Refund, refund.Kind);
        Assert.Equal("PAY-001", refund.ReferenceTransactionId);

        var transfer = preview.Rows.Single(row =>
            row.Transaction?.SourceTransactionId == "TRN-001").Transaction!;
        Assert.Equal(ImportedTransactionKind.Transfer, transfer.Kind);
        Assert.Equal("Bank Transfer to Bank", transfer.Description);

        Assert.DoesNotContain(preview.Rows, row =>
            row.Transaction?.SourceTransactionId is "PENDING-001" or "MEMO-001" or "HOLD-001");
        Assert.Contains(preview.Rows, row =>
            row.Error == "PayPal gross plus fee must equal net.");
    }

    [Fact]
    public async Task Import_DetectsRepeatedPayPalTransactions()
    {
        var repository = new InMemoryImportRepository();
        var service = new CsvImportService(
            new GenericCsvParser(),
            repository,
            CreateParser());
        var request = CreateRequest(ReadFixture());

        var first = await service.ImportAsync(request);
        var second = await service.ImportAsync(request);

        Assert.Equal(3, first.PendingCount);
        Assert.Equal(0, first.DuplicateCount);
        Assert.Equal(1, first.ErrorCount);
        Assert.Equal(3, first.SkippedCount);
        Assert.Equal(0, second.PendingCount);
        Assert.Equal(3, second.DuplicateCount);
        Assert.Equal(1, second.ErrorCount);
        Assert.Equal(3, second.SkippedCount);
    }

    [Fact]
    public void Parse_RejectsMissingRequiredRowValues()
    {
        const string csv = """
            Date,Time,TimeZone,Name,Type,Status,Currency,Gross,Fee,Net,Transaction ID,Reference Txn ID,Balance Impact
            06/01/2026,10:15:30,CDT,Fake Customer,Express Checkout Payment,,USD,100.00,-3.49,96.51,PAY-001,,Credit
            """;

        var preview = CreateParser().Parse(CreateRequest(csv));

        var row = Assert.Single(preview.Rows);
        Assert.Equal("PayPal column 'Status' is required.", row.Error);
    }

    [Fact]
    public void Parse_StagesBalanceAffectingReversedRows()
    {
        const string csv = """
            Date,Time,TimeZone,Name,Type,Status,Currency,Gross,Fee,Net,Transaction ID,Reference Txn ID,Balance Impact
            06/01/2026,10:15:30,CDT,Fake Customer,Payment Reversal,Reversed,USD,-25.00,0.00,-25.00,REV-001,PAY-001,Debit
            """;

        var preview = CreateParser().Parse(CreateRequest(csv));

        var row = Assert.Single(preview.Rows);
        Assert.Null(row.Error);
        Assert.Equal("Reversed", row.Transaction!.SourceStatus);
        Assert.Equal(ImportedTransactionKind.Payment, row.Transaction.Kind);
        Assert.Equal(0, preview.SkippedCount);
    }

    [Fact]
    public void Parse_TreatsBlankFeesAsZero()
    {
        const string csv = """
            Date,Time,TimeZone,Name,Type,Status,Currency,Gross,Fee,Net,Transaction ID,Reference Txn ID,Balance Impact
            06/01/2026,10:15:30,CDT,,Bank Transfer to Bank,Completed,USD,-50.00,,-50.00,TRN-001,,Debit
            """;

        var preview = CreateParser().Parse(CreateRequest(csv));

        var transaction = Assert.Single(preview.Rows).Transaction!;
        Assert.Equal(0m, transaction.FeeAmount);
        Assert.Equal(-50m, transaction.NetAmount);
    }

    [Fact]
    public void Parse_AcceptsCsvWithoutBalanceImpact()
    {
        const string csv = """
            Date,Time,TimeZone,Name,Type,Status,Currency,Gross,Fee,Net,Transaction ID,Reference Txn ID
            06/01/2026,10:15:30,CDT,Fake Customer,Express Checkout Payment,Completed,USD,100.00,-3.49,96.51,PAY-001,
            """;

        var preview = CreateParser().Parse(CreateRequest(csv));

        Assert.Equal(1, preview.ValidCount);
        Assert.Equal(0, preview.ErrorCount);
        Assert.Equal(0, preview.SkippedCount);
    }

    [Fact]
    public void Parse_AllowsBlankTransactionIdsAndUsesFallbackFingerprint()
    {
        const string csv = """
            Date,Time,TimeZone,Name,Type,Status,Currency,Gross,Fee,Net,Transaction ID,Reference Txn ID,Balance Impact
            06/01/2026,10:15:30,CDT,PayPal Adjustment,General Adjustment,Completed,USD,12.00,0.00,12.00,,,Credit
            """;

        var preview = CreateParser().Parse(CreateRequest(csv));

        var transaction = Assert.Single(preview.Rows).Transaction!;
        Assert.Null(transaction.SourceTransactionId);
        Assert.Equal(
            ImportFingerprint.Create(
                CsvImportProfiles.PayPalName,
                new DateOnly(2026, 6, 1),
                12m,
                "PayPal Adjustment"),
            transaction.Fingerprint);
    }

    [Fact]
    public void PendingFundingRequiresAnObservedCreditInTheSameCurrency()
    {
        const string csv = """
            Date,Time,TimeZone,Name,Type,Status,Currency,Gross,Fee,Net,Transaction ID,Reference Txn ID,Balance Impact,Balance
            01/01/2026,09:00:00,UTC,,Bank Deposit to PP Account,Pending,USD,9,,9,FIRST,,Credit,9
            01/01/2026,09:01:00,UTC,,Bank Deposit to PP Account ,Pending,USD,12,,12,FUND,,Credit,21
            01/01/2026,09:02:00,UTC,,Bank Deposit to PP Account,Pending,USD,8,,8,BAD,,Credit,21
            01/01/2026,09:03:00,UTC,,Bank Deposit to PP Account,Pending,EUR,2,,2,OTHER,,Credit,23
            01/01/2026,09:04:00,UTC,,Mobile Payment,Pending,USD,2,,2,SALE,,Credit,23
            01/01/2026,09:02:00,UTC,,Bank Deposit to PP Account,Pending,USD,2,,2,EARLY,,Credit,25
            """;
        var preview = CreateParser().Parse(CreateRequest(csv));
        var deposit = Assert.Single(preview.Rows).Transaction!;
        Assert.Equal(5, preview.SkippedCount);
        Assert.Equal("FUND", deposit.SourceTransactionId);
        Assert.Equal("Pending", deposit.SourceStatus);
        Assert.Equal(ImportedTransactionKind.Transfer, deposit.Kind);
        Assert.Equal(21m, deposit.Balance);
    }

    [Fact]
    public void ConvertedPurchaseUsesTheActualDebitOnlyWhenForeignLegsCancel()
    {
        const string csv = """
            Date,Time,TimeZone,Name,Type,Status,Currency,Gross,Fee,Net,Transaction ID,Reference Txn ID,Balance Impact
            02/01/2026,10:00:00,UTC,Sample shop,Express Checkout Payment,Completed,EUR,-20,0,-20,BUY,,Debit
            02/01/2026,10:00:00,UTC,,General Currency Conversion,Completed,USD,-23,0,-23,USDLEG,BUY,Debit
            02/01/2026,10:00:00,UTC,,General Currency Conversion,Completed,EUR,20,0,20,EURLEG,BUY,Credit
            """;
        var request = CreateRequest(csv) with { AccountCurrency = "USD" };
        var preview = CreateParser().Parse(request);
        var purchase = Assert.Single(preview.Rows).Transaction!;
        Assert.Equal(2, preview.SkippedCount);
        Assert.Equal("USDLEG", purchase.SourceTransactionId);
        Assert.Equal(-23m, purchase.Amount);
        Assert.Equal("Sample shop", purchase.Description);
        Assert.Contains("EURLEG", purchase.RawPayloadJson);
        var unmatched = request with { CsvContent = csv.Replace("20,0,20,", "21,0,21,") };
        Assert.Equal(3, CreateParser().Parse(unmatched).ValidCount);
    }

    private static PayPalCsvParser CreateParser() => new();

    private static CsvImportRequest CreateRequest(string csv)
    {
        var headers = new GenericCsvParser().ReadHeaders(csv);
        var mapping = CsvImportProfiles
            .Get(CsvImportProfiles.PayPalName)
            .CreateMapping(headers);
        return new CsvImportRequest(
            Guid.Parse("10000000-0000-0000-0000-000000000001"),
            CsvImportProfiles.PayPalName,
            "paypal.csv",
            csv,
            mapping);
    }

    private static string ReadFixture()
    {
        return File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "Fixtures", "paypal.csv"));
    }
}
