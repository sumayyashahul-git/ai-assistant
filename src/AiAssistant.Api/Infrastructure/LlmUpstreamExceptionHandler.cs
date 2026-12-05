using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;

namespace AiAssistant.Api.Infrastructure;

/// <summary>
/// Treats the model server and the database like any other upstream dependency: if it is down, return 503;
/// if it is too slow, return 504. Clients get a clear ProblemDetails body instead of a bare 500.
/// </summary>
internal sealed class LlmUpstreamExceptionHandler(
    IProblemDetailsService problemDetailsService,
    ILogger<LlmUpstreamExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        (int Status, string Title)? mapped = exception switch
        {
            HttpRequestException =>
                (StatusCodes.Status503ServiceUnavailable, "The model server (Ollama) is not reachable."),
            SqlException =>
                (StatusCodes.Status503ServiceUnavailable, "The database is not reachable."),
            TaskCanceledException when !httpContext.RequestAborted.IsCancellationRequested =>
                (StatusCodes.Status504GatewayTimeout, "The model took too long to respond."),
            _ => null
        };

        if (mapped is not { } error)
        {
            return false;
        }

        logger.LogWarning(exception, "Upstream failure: {Title}", error.Title);

        httpContext.Response.StatusCode = error.Status;
        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = error.Status,
                Title = error.Title,
                Detail = exception is SqlException
                    ? "Check that SQL Server LocalDB is running: sqllocaldb info MSSQLLocalDB"
                    : "Check that Ollama is running and the model is pulled: GET /api/health/ollama"
            }
        });
    }
}
