using FinancialApp.Core.Api;
using FinancialApp.Core.Imports;
using FinancialApp.Core.Organizations;
using FinancialApp.Importers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.VisualBasic.FileIO;

namespace FinancialApp.Api.Endpoints;

public static class ShopifyEndpoints
{
    public static void MapShopify(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/organizations/{organizationId:guid}/shopify/{operation}", async (
            Guid organizationId, string operation, ShopifyRequest request, [FromServices] ShopifyImportService service,
            [FromServices] IOrganizationRepository organizations, CancellationToken token) =>
        {
            var company = await organizations.GetByIdAsync(organizationId, token);
            if (company == null) return Results.NotFound();
            if (company.BaseCurrency != "USD" || request.Start == default || request.Start > request.End ||
                request.End == DateOnly.MaxValue)
                return Results.BadRequest(EndpointGuards.Error("Select a USD company and a valid date range."));
            try
            {
                return operation switch
                {
                    "summary" or "setup" => Results.Ok(await service.Summary(organizationId, request, operation == "setup", token)),
                    "statement" when request.Csv != null => Results.Ok(await service.Statement(organizationId, request.Csv, token)),
                    "orders" => Results.Ok(await service.Orders(organizationId, request, token)),
                    "payouts" => Results.Ok(await service.Payouts(organizationId, request, token)),
                    _ => Results.NotFound()
                };
            }
            catch (ImportPostingException ex) { return Results.BadRequest(EndpointGuards.Error(ex.Message)); }
            catch (Exception ex) when (ex is KeyNotFoundException or MalformedLineException or System.Text.Json.JsonException
                or HttpRequestException or InvalidOperationException or TaskCanceledException or OverflowException)
            {
                return Results.BadRequest(EndpointGuards.Error(request.Csv != null
                    ? "Check the Shopify CSV format, column names and amounts."
                    : "Shopify data unavailable. Check credentials, permissions and payout details, or retry a shorter range."));
            }
        });
    }
}
