using FinancialApp.Core.Accounting;
using Npgsql;
using Microsoft.AspNetCore.Diagnostics;

namespace FinancialApp.Api.Errors;

public sealed class ApiExceptionHandler : IExceptionHandler
{
    private readonly ILogger<ApiExceptionHandler> logger;

    public ApiExceptionHandler(ILogger<ApiExceptionHandler> logger)
    {
        this.logger = logger;
    }

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var message = exception switch
        {
            AccountingException accounting => accounting.Message,
            PostgresException { SqlState: "TB001" } => "The accounting period is closed. Choose a later date.",
            PostgresException { ConstraintName: "ux_imported_transactions_account_fingerprint" } =>
                "Another import added a matching transaction. Preview and retry this file.",
            PostgresException { ConstraintName: "one_reversal" } => "That adjustment has already been reversed.",
            _ => null
        };
        if (message is not null)
        {
            httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
            await httpContext.Response.WriteAsJsonAsync(new { error = message }, cancellationToken);
            return true;
        }

        logger.LogError(
            "Unhandled API request failure of type {ExceptionType}. Trace ID: {TraceId}",
            exception.GetType().Name,
            httpContext.TraceIdentifier);

        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await httpContext.Response.WriteAsJsonAsync(
            new
            {
                error = "The request could not be completed.",
                traceId = httpContext.TraceIdentifier,
            },
            cancellationToken);

        return true;
    }
}
