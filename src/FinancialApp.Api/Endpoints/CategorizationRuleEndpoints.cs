using System.Globalization;
using System.Text.RegularExpressions;
using FinancialApp.Api.Categorization;
using FinancialApp.Core.Accounting;
using FinancialApp.Core.Api;
using FinancialApp.Core.Imports;
using FinancialApp.Api.Imports;
using FinancialApp.Core.Categorization;
using FinancialApp.Core.Organizations;
using Microsoft.AspNetCore.Mvc;

namespace FinancialApp.Api.Endpoints;

public static class CategorizationRuleEndpoints
{
    private sealed record PreviewOnly;

    private static readonly HashSet<string> TextMatchFields =
    [
        "description",
        "raw_description",
        "source",
        "source_type",
        "source_status",
        "kind",
        "currency"
    ];

    public static IEndpointRouteBuilder MapCategorizationRuleEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/organizations/{organizationId:guid}/categorization-rules", async (
            Guid organizationId,
            [FromServices] IOrganizationRepository organizationRepository,
            [FromServices] ICategorizationRuleRepository ruleRepository,
            CancellationToken cancellationToken) =>
        {
            if (!await EndpointGuards.OrganizationExistsAsync(
                    organizationRepository,
                    organizationId,
                    cancellationToken))
            {
                return Results.NotFound();
            }

            var rules = await ruleRepository.ListAsync(organizationId, cancellationToken);
            return Results.Ok(rules.Select(CategorizationRuleResponse.FromRule));
        });

        const string root = "/organizations/{organizationId:guid}/categorization-rules";
        endpoints.MapPost(root, SaveOrPreviewAsync);
        endpoints.MapPut(root + "/{ruleId:guid}", SaveOrPreviewAsync);
        endpoints.MapPost(root + "/preview", SaveOrPreviewAsync).WithMetadata(new PreviewOnly());
        endpoints.MapPost(root + "/{ruleId:guid}/preview", SaveOrPreviewAsync).WithMetadata(new PreviewOnly());

        endpoints.MapDelete(root + "/{ruleId:guid}", async (Guid organizationId, Guid ruleId,
            [FromServices] ICategorizationRuleRepository repository, CancellationToken token) =>
            await repository.DeleteAsync(organizationId, ruleId, token)
                ? Results.NoContent()
                : Results.BadRequest(EndpointGuards.Error("Rule missing or linked to transactions. Disable linked rules instead.")));

        endpoints.MapPost(root + "/{ruleId:guid}/apply", async (Guid organizationId, Guid ruleId,
            ApplySavedRuleCommand request, [FromServices] ICategorizationRuleRepository rules,
            [FromServices] IImportRepository imports, CancellationToken token) =>
        {
            var rule = (await rules.ListActiveAsync(organizationId, token)).SingleOrDefault(r => r.Id == ruleId);
            if (rule != null && request.TransactionIds is { Length: > 0 } && request.Rule == Summary(rule))
            {
                var count = await imports.ApplyRuleAsync(rule, request.TransactionIds, token);
                if (count > 0)
                {
                    return Results.Ok(new CategorizeImportedTransactionsResult(count));
                }
            }
            return Results.BadRequest(EndpointGuards.Error("Rule or pending matches changed. Refresh and preview again."));
        });
        return endpoints;
    }

    private static CategorizationRuleSummary Summary(CategorizationRule rule) =>
        new(rule.Id, rule.OrganizationId, rule.Name, rule.MatchField,
            CategorizationRuleOperatorNames.ToStorageValue(rule.MatchOperator), rule.MatchValue,
            rule.TargetAccountId, rule.Priority, rule.IsActive);

    private static async Task<IResult> SaveOrPreviewAsync(Guid organizationId,
        CreateCategorizationRuleRequest request, HttpContext context,
        [FromServices] IOrganizationRepository organizations, [FromServices] IAccountRepository accounts,
        [FromServices] ICategorizationRuleRepository rules, [FromServices] IImportRepository imports,
        CancellationToken token)
    {
        if (!await EndpointGuards.OrganizationExistsAsync(organizations, organizationId, token))
        {
            return Results.NotFound();
        }
        Guid? ruleId = Guid.TryParse(context.Request.RouteValues["ruleId"]?.ToString(), out var id) ? id : null;
        var original = ruleId == null ? null :
            (await rules.ListAsync(organizationId, token)).SingleOrDefault(r => r.Id == ruleId);
        if (ruleId != null && original == null)
        {
            return Results.NotFound();
        }

        var scoped = original?.MatchField == SimilarTransactions.RuleField;
        if (scoped && (request.MatchField != SimilarTransactions.RuleField || request.MatchOperator != "equals"))
        {
            return Results.BadRequest(EndpointGuards.Error("Merchant rules must keep their source and direction."));
        }
        var fields = scoped ? request with { MatchField = "description" } : request;
        if (!TryValidate(fields, out var op, out var error))
        {
            return Results.BadRequest(EndpointGuards.Error(error));
        }
        var account = await accounts.GetByIdAsync(organizationId, request.TargetAccountId, token);
        if (account == null || (!account.IsActive && (request.IsActive || original?.TargetAccountId != account.Id)))
        {
            return Results.BadRequest(EndpointGuards.Error("Target account must be an active account in this organization."));
        }
        var value = request.MatchValue.Trim();
        if (scoped)
        {
            var scope = MerchantScope.Parse(original!.MatchValue);
            if (scope.Account == account.Id || scope.Currency != account.Currency)
            {
                return Results.BadRequest(EndpointGuards.Error("Choose a different account in the merchant's currency."));
            }
            value = scope.Prefix + SimilarTransactions.NormalizeDescription(value);
        }

        var rule = new CategorizationRule
        {
            Id = original?.Id ?? Guid.NewGuid(), OrganizationId = organizationId, Name = request.Name.Trim(),
            MatchField = request.MatchField.Trim().ToLowerInvariant(), MatchOperator = op,
            MatchValue = value, TargetAccountId = account.Id, Priority = request.Priority, IsActive = request.IsActive
        };
        if (context.GetEndpoint()?.Metadata.GetMetadata<PreviewOnly>() != null)
        {
            var rows = await imports.ListTransactionsAsync(organizationId, ImportedTransactionStatus.Pending, token);
            var engine = new CategorizationRuleEngine();
            return Results.Ok(rows.Where(row => engine.MatchesPending(row, rule, account.Currency))
                .Select(ImportedTransactionResponse.FromTransaction).ToList());
        }
        if (original == null)
        {
            await rules.AddAsync(rule, token);
            return Results.Created($"/organizations/{organizationId}/categorization-rules/{rule.Id}",
                CategorizationRuleResponse.FromRule(rule));
        }
        if (!await rules.UpdateAsync(original, rule, token))
        {
            return Results.BadRequest(EndpointGuards.Error("Rule changed or this merchant already has an active rule. Refresh and retry."));
        }
        return Results.Ok(CategorizationRuleResponse.FromRule(rule));
    }

    private static bool TryValidate(
        CreateCategorizationRuleRequest request,
        out CategorizationRuleOperator matchOperator,
        out string validationError)
    {
        matchOperator = default;

        if (string.IsNullOrWhiteSpace(request.Name))
        {
            validationError = "Rule name is required.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(request.MatchValue))
        {
            validationError = "Rule match value is required.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(request.MatchField))
        {
            validationError = "Rule match field is required.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(request.MatchOperator))
        {
            validationError = "Rule match operator is required.";
            return false;
        }

        if (!CategorizationRuleOperatorNames.TryParse(request.MatchOperator, out matchOperator))
        {
            validationError = "Rule match operator is not supported.";
            return false;
        }

        if (request.Priority < 0)
        {
            validationError = "Rule priority must be zero or greater.";
            return false;
        }

        var matchField = request.MatchField.Trim().ToLowerInvariant();
        var isAmountOperator = matchOperator is
            CategorizationRuleOperator.AmountEquals or
            CategorizationRuleOperator.AmountBetween;
        if (isAmountOperator)
        {
            if (!string.Equals(matchField, "amount", StringComparison.Ordinal))
            {
                validationError = "Amount rules must use the amount match field.";
                return false;
            }

            if (!IsValidAmountValue(matchOperator, request.MatchValue))
            {
                validationError = matchOperator == CategorizationRuleOperator.AmountEquals
                    ? "Amount equals rules require one decimal value."
                    : "Amount between rules require a lower and upper amount, such as -100..-10.";
                return false;
            }
        }
        else if (!TextMatchFields.Contains(matchField))
        {
            validationError = "Rule match field is not supported.";
            return false;
        }

        if (matchOperator == CategorizationRuleOperator.Regex)
        {
            try
            {
                _ = new Regex(
                    request.MatchValue,
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                    TimeSpan.FromMilliseconds(250));
            }
            catch (ArgumentException)
            {
                validationError = "Rule regular expression is invalid.";
                return false;
            }
        }

        validationError = string.Empty;
        return true;
    }

    private static bool IsValidAmountValue(
        CategorizationRuleOperator matchOperator,
        string matchValue)
    {
        if (matchOperator == CategorizationRuleOperator.AmountEquals)
        {
            return decimal.TryParse(
                matchValue,
                NumberStyles.Number | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out _);
        }

        var bounds = matchValue.Split(
            ["..", ","],
            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return bounds.Length == 2
            && decimal.TryParse(bounds[0], NumberStyles.Number, CultureInfo.InvariantCulture, out var lower)
            && decimal.TryParse(bounds[1], NumberStyles.Number, CultureInfo.InvariantCulture, out var upper)
            && lower <= upper;
    }
}
