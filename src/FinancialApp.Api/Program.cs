using FinancialApp.Api.Endpoints;
using FinancialApp.Api.Errors;
using FinancialApp.Api.Health;
using FinancialApp.Api.Startup;
using FinancialApp.Core.Accounting;
using FinancialApp.Core.Categorization;
using FinancialApp.Core.Imports;
using FinancialApp.Core.Organizations;
using FinancialApp.Core.Reconciliation;
using FinancialApp.Data.Database;
using FinancialApp.Data.Repositories;
using FinancialApp.Importers;
using FinancialApp.Reports;

var builder = WebApplication.CreateBuilder(args);
var storeSettings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
    ".config", "titusbooks", "shopify.json");
if (File.Exists(storeSettings))
{
    var stores = new ConfigurationBuilder().AddJsonFile(storeSettings).Build();
    foreach (var item in stores.GetSection("Shopify").AsEnumerable().Where(x => x.Value != null))
        builder.Configuration[item.Key] = item.Value;
}
builder.Services.AddHttpClient<IShopifyReader, FinancialApp.Api.Imports.ShopifyReader>()
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    .RemoveAllLoggers();

builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddProblemDetails();
builder.Services.AddSingleton<DatabaseHealthCheck>();
builder.Services.AddSingleton<DatabaseMigrationStartupTask>();

var postgresConnectionString = ConnectionStringProvider.GetPostgresConnectionString(builder.Configuration);
if (!string.IsNullOrWhiteSpace(postgresConnectionString))
{
    builder.Services.AddSingleton(new DatabaseConnectionFactory(postgresConnectionString));
    builder.Services.AddScoped<IOrganizationRepository, PostgresOrganizationRepository>();
    builder.Services.AddScoped<IAccountRepository, PostgresAccountRepository>();
    builder.Services.AddScoped<IJournalEntryRepository, PostgresJournalEntryRepository>();
    builder.Services.AddScoped<ILedgerRepository, PostgresLedgerRepository>();
    builder.Services.AddScoped<AdjustmentService>();
    builder.Services.AddScoped<IImportRepository, PostgresImportRepository>();
    builder.Services.AddScoped<IImportPostingRepository, PostgresImportPostingRepository>();
    builder.Services.AddScoped<ICategorizationRuleRepository, PostgresCategorizationRuleRepository>();
    builder.Services.AddScoped<IFinancialReportRepository, PostgresFinancialReportRepository>();
    builder.Services.AddScoped<IReconciliationRepository, PostgresReconciliationRepository>();
    builder.Services.AddScoped<DefaultChartOfAccountsSeeder>();
    builder.Services.AddScoped<AccountingService>();
    builder.Services.AddScoped<FinancialReportService>();
    builder.Services.AddScoped<ReconciliationService>();
    builder.Services.AddScoped<GenericCsvParser>();
    builder.Services.AddScoped<PayPalCsvParser>();
    // PostgreSQL evaluates all rules inside the import transaction, after detecting transfers.
    builder.Services.AddScoped(services => new CsvImportService(
        services.GetRequiredService<GenericCsvParser>(), services.GetRequiredService<IImportRepository>(),
        services.GetRequiredService<PayPalCsvParser>()));
    builder.Services.AddScoped<ImportPostingService>();
    builder.Services.AddScoped<ShopifyImportService>();
    builder.Services.AddSingleton<CategorizationRuleEngine>();
}

var app = builder.Build();

app.UseExceptionHandler();

app.Services
    .GetRequiredService<DatabaseMigrationStartupTask>()
    .RunIfEnabled();

app.MapHealthEndpoints();
app.MapOrganizationEndpoints();
app.MapAccountEndpoints();
app.MapTransactionEndpoints();
app.MapReportEndpoints();
app.MapLedgerEndpoints();
app.MapImportEndpoints();
app.MapShopify();
app.MapCategorizationRuleEndpoints();
app.MapReconciliationEndpoints();

app.Run();

public partial class Program;
