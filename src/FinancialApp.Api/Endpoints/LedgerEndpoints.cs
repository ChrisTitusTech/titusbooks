using FinancialApp.Api.Accounting;
using FinancialApp.Core.Accounting;
using FinancialApp.Core.Organizations;
using FinancialApp.Reports;
using Microsoft.AspNetCore.Mvc;

namespace FinancialApp.Api.Endpoints;

public static class LedgerEndpoints
{
    public static void MapLedgerEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/organizations/{organizationId:guid}");
        group.MapGet("/journal-entries/{entryId:guid}", async (
            Guid organizationId, Guid entryId, [FromServices] ILedgerRepository ledger, CancellationToken token) =>
        {
            var lines = await ledger.ReadAsync(organizationId, null, null, null, entryId, token);
            return lines.Count == 0 ? Results.NotFound() : Results.Ok(lines);
        });

        group.MapPost("/journal-entries/adjustments", async (
            Guid organizationId, Adjustment request, [FromServices] AdjustmentService service,
            [FromServices] IOrganizationRepository organizations, CancellationToken token) =>
        {
            var company = await organizations.GetByIdAsync(organizationId, token);
            if (company is null)
            {
                return Results.NotFound();
            }

            var entry = await service.PostAsync(organizationId, company.BaseCurrency, request, token);
            return Results.Created($"/organizations/{organizationId}/journal-entries/{entry.Id}",
                JournalEntryResponse.FromJournalEntry(entry));
        });

        group.MapPost("/journal-entries/{entryId:guid}/reverse", async (
            Guid organizationId, Guid entryId, Reversal request, [FromServices] AdjustmentService service,
            CancellationToken token) =>
        {
            var entry = await service.ReverseAsync(organizationId, entryId, request, token);
            return Results.Created($"/organizations/{organizationId}/journal-entries/{entry.Id}",
                JournalEntryResponse.FromJournalEntry(entry));
        });

        foreach (var name in new[] { "general-ledger", "trial-balance", "balance-sheet" })
        {
            foreach (var csv in new[] { false, true })
            {
                group.MapGet($"/reports/{name}" + (csv ? "/csv" : ""), async (
                    Guid organizationId, DateOnly endDate, DateOnly? startDate, Guid? accountId, Guid? entryId,
                    [FromServices] ILedgerRepository ledger, [FromServices] IOrganizationRepository organizations,
                    CancellationToken token) =>
                {
                    if (!await EndpointGuards.OrganizationExistsAsync(organizations, organizationId, token))
                    {
                        return Results.NotFound();
                    }

                    if (name != "general-ledger" && (accountId.HasValue || entryId.HasValue || startDate.HasValue))
                    {
                        return Results.BadRequest(EndpointGuards.Error("Use only an end date for an as-of report."));
                    }

                    if (startDate > endDate)
                    {
                        return Results.BadRequest(EndpointGuards.Error("Start date must not follow end date."));
                    }

                    var lines = await ledger.ReadAsync(organizationId, startDate, endDate, accountId, entryId, token);
                    var report = LedgerReports.Build(name, lines);
                    return csv
                        ? Results.Text(ReportCsvExporter.Export(name, startDate, endDate, report), "text/csv")
                        : Results.Ok(report);
                });
            }
        }
    }
}
