using FinancialApp.Core.Api;
using FinancialApp.Api.Imports;
using FinancialApp.Core.Accounting;
using FinancialApp.Core.Imports;
using FinancialApp.Core.Organizations;
using FinancialApp.Importers;
using Microsoft.AspNetCore.Mvc;

namespace FinancialApp.Api.Endpoints;

public static class ImportEndpoints
{
    public static IEndpointRouteBuilder MapImportEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/imports/csv/headers", (
            CsvHeadersRequest request,
            [FromServices] GenericCsvParser parser) =>
        {
            try
            {
                return Results.Ok(parser.ReadHeaders(request.CsvContent));
            }
            catch (InvalidOperationException exception)
            {
                return Results.BadRequest(EndpointGuards.Error(exception.Message));
            }
        });

        endpoints.MapPost("/organizations/{organizationId:guid}/imports/csv/preview", async (
            Guid organizationId,
            CsvImportApiRequest request,
            [FromServices] IOrganizationRepository organizationRepository,
            [FromServices] IAccountRepository accounts,
            [FromServices] CsvImportService importService,
            CancellationToken cancellationToken) =>
        {
            if (!await EndpointGuards.OrganizationExistsAsync(organizationRepository, organizationId, cancellationToken))
            {
                return Results.NotFound();
            }

            try
            {
                var input = await request.ToImportRequestAsync(organizationId, accounts, cancellationToken);
                return Results.Ok(CsvImportPreviewResponse.FromPreview(importService.Preview(input), request.SourceAccountId));
            }
            catch (InvalidOperationException exception)
            {
                return Results.BadRequest(EndpointGuards.Error(exception.Message));
            }
        });

        endpoints.MapPost("/organizations/{organizationId:guid}/imports/csv", async (
            Guid organizationId,
            CsvImportApiRequest request,
            [FromServices] IOrganizationRepository organizationRepository,
            [FromServices] IAccountRepository accounts,
            [FromServices] CsvImportService importService,
            CancellationToken cancellationToken) =>
        {
            if (!await EndpointGuards.OrganizationExistsAsync(organizationRepository, organizationId, cancellationToken))
            {
                return Results.NotFound();
            }

            try
            {
                var result = await importService.ImportAsync(
                    await request.ToImportRequestAsync(organizationId, accounts, cancellationToken),
                    cancellationToken);
                return Results.Ok(CsvImportResultResponse.FromResult(result));
            }
            catch (InvalidOperationException exception)
            {
                return Results.BadRequest(EndpointGuards.Error(exception.Message));
            }
        });

        endpoints.MapGet("/organizations/{organizationId:guid}/imports/transactions", async (
            Guid organizationId,
            string? status,
            [FromServices] IOrganizationRepository organizationRepository,
            [FromServices] IImportRepository importRepository,
            CancellationToken cancellationToken) =>
        {
            if (!await EndpointGuards.OrganizationExistsAsync(organizationRepository, organizationId, cancellationToken))
            {
                return Results.NotFound();
            }

            ImportedTransactionStatus? statusFilter = null;
            if (!string.IsNullOrWhiteSpace(status) && status is not ("Matched Transfers" or "Possible Transfers" or "Refunds and Reversals"))
            {
                if (!Enum.TryParse<ImportedTransactionStatus>(
                        status,
                        ignoreCase: true,
                        out var parsedStatus))
                {
                    return Results.BadRequest(EndpointGuards.Error(
                        "Import status filter is not supported."));
                }

                statusFilter = parsedStatus;
            }

            var transactions = await importRepository.ListTransactionsAsync(
                organizationId,
                statusFilter,
                cancellationToken);
            var filtered = transactions.Where(row => status switch
            {
                "Matched Transfers" => row.Transfer?.State is "matched" or "posted" or "historical",
                "Possible Transfers" => row.Transfer?.State == "possible",
                "Refunds and Reversals" => row.Transfer?.State is "refund" or "reversed",
                _ => true
            });
            return Results.Ok(filtered.Select(ImportedTransactionResponse.FromTransaction));
        });

        endpoints.MapPost("/organizations/{organizationId:guid}/imports/transactions/bank-transfer", async (
            Guid organizationId, BankTransferCommand request, [FromServices] IImportRepository repository,
            CancellationToken token) =>
        {
            try
            {
                await repository.StageBankTransferAsync(organizationId, request.TransactionId,
                    request.OtherAccountId, request.PeerId, token);
                return Results.NoContent();
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(EndpointGuards.Error(exception.Message));
            }
        });

        endpoints.MapPost("/organizations/{organizationId:guid}/imports/transactions/transfer", async (
            Guid organizationId,
            ChangeTransferCommand request,
            [FromServices] IImportRepository repository,
            CancellationToken cancellationToken) =>
        {
            var changed = await repository.ChangeTransferAsync(
                organizationId, request.FirstId, request.SecondId, request.Undo, cancellationToken);
            return changed ? Results.NoContent() : Results.BadRequest(EndpointGuards.Error(
                "Select a valid unposted transfer pair. Refresh the inbox if the rows have changed."));
        });

        endpoints.MapPost("/organizations/{organizationId:guid}/imports/transactions/{transactionId:guid}/rule", async (
            Guid organizationId, Guid transactionId, CreateImportRuleCommand request,
            [FromServices] IImportRepository repository, CancellationToken cancellationToken) =>
        {
            try
            {
                var count = await repository.CreateAndApplyRuleAsync(
                    organizationId, transactionId, request.CategoryAccountId, cancellationToken);
                return Results.Ok(new CategorizeImportedTransactionsResult(count));
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(EndpointGuards.Error(exception.Message));
            }
        });

        endpoints.MapPost("/organizations/{organizationId:guid}/imports/transactions/categorize", async (
            Guid organizationId,
            CategorizeImportedTransactionsRequest request,
            [FromServices] IOrganizationRepository organizationRepository,
            [FromServices] IAccountRepository accountRepository,
            [FromServices] IImportRepository importRepository,
            CancellationToken cancellationToken) =>
        {
            if (!await EndpointGuards.OrganizationExistsAsync(
                    organizationRepository,
                    organizationId,
                    cancellationToken))
            {
                return Results.NotFound();
            }

            if (request.TransactionIds.Count == 0)
            {
                return Results.BadRequest(EndpointGuards.Error(
                    "Select at least one imported transaction."));
            }

            var account = await accountRepository.GetByIdAsync(
                organizationId,
                request.CategoryAccountId,
                cancellationToken);
            if (account is null || !account.IsActive)
            {
                return Results.BadRequest(EndpointGuards.Error(
                    "Category must be an active account in this organization."));
            }

            var categorized = await importRepository.CategorizeTransactionsAsync(
                organizationId,
                request.TransactionIds,
                request.CategoryAccountId,
                cancellationToken);
            if (categorized == 0)
            {
                return Results.BadRequest(EndpointGuards.Error(
                    "Choose a category different from the posting account. Select pending or categorized rows and undo matched transfers before recategorizing."));
            }

            return Results.Ok(new CategorizeImportedTransactionsResult(categorized));
        });

        endpoints.MapPost("/organizations/{organizationId:guid}/imports/transactions/post", async (
            Guid organizationId,
            PostImportedTransactionsRequest request,
            [FromServices] IOrganizationRepository organizationRepository,
            [FromServices] ImportPostingService postingService,
            CancellationToken cancellationToken) =>
        {
            if (!await EndpointGuards.OrganizationExistsAsync(
                    organizationRepository,
                    organizationId,
                    cancellationToken))
            {
                return Results.NotFound();
            }

            try
            {
                var result = await postingService.PostAsync(
                    organizationId,
                    request.SourceAccountId,
                    request.TransactionIds ?? [],
                    request.MerchantFeeAccountId,
                    cancellationToken);
                return Results.Ok(new PostImportedTransactionsResponse(
                    result.PostedCount,
                    result.JournalEntryIds));
            }
            catch (ImportPostingException exception)
            {
                return Results.BadRequest(EndpointGuards.Error(exception.Message));
            }
        });

        return endpoints;
    }
}
