using AiAssistant.Api.Database;
using Dapper;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AiAssistant.Api.Knowledge;

public static class DocumentEndpoints
{
    public static IEndpointRouteBuilder MapDocumentEndpoints(this IEndpointRouteBuilder app, string documentsRoot)
    {
        var group = app.MapGroup("/api/documents").WithTags("Documents").RequireAuthorization();

        // The policies this user can see (Row-Level Security filters the rest).
        group.MapGet("/", async (SqlConnectionFactory db, CancellationToken ct) =>
        {
            await using var connection = await db.OpenAsync(ct);
            var documents = await connection.QueryAsync<DocumentInfo>(new CommandDefinition(
                """
                SELECT d.Id, d.Title, d.Department, d.Pages,
                       (SELECT COUNT(*) FROM dbo.DocumentChunks c WHERE c.DocumentId = d.Id) AS Chunks
                FROM dbo.Documents AS d
                ORDER BY CASE WHEN d.Department IS NULL THEN 0 ELSE 1 END, d.Title;
                """,
                cancellationToken: ct));
            return TypedResults.Ok(documents);
        });

        // Retrieval only, no model: shows exactly which passages search finds and their scores.
        // Useful for debugging RAG — if retrieval is wrong, the answer will be wrong too.
        group.MapGet("/search", async (string q, PolicySearch search, CancellationToken ct) =>
            TypedResults.Ok(await search.SearchAsync(q, top: 5, ct)));

        // Opens the original PDF, but only if this user is allowed to see it.
        group.MapGet("/{id:int}/file", async Task<Results<FileStreamHttpResult, NotFound>> (
            int id, SqlConnectionFactory db, CancellationToken ct) =>
        {
            await using var connection = await db.OpenAsync(ct);
            var fileName = await connection.ExecuteScalarAsync<string?>(new CommandDefinition(
                "SELECT FileName FROM dbo.Documents WHERE Id = @id;", new { id }, cancellationToken: ct));

            if (fileName is null)
            {
                return TypedResults.NotFound();
            }

            var fullRoot = Path.GetFullPath(documentsRoot);
            var path = Path.GetFullPath(Path.Combine(fullRoot, fileName));
            if (!path.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            {
                return TypedResults.NotFound();
            }

            return TypedResults.File(File.OpenRead(path), "application/pdf");
        });

        return app;
    }
}

public sealed class DocumentInfo
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string? Department { get; set; }
    public int Pages { get; set; }
    public int Chunks { get; set; }
}
