using AiAssistant.Api.Configuration;
using AiAssistant.Api.Database;
using AiAssistant.Api.Identity;
using Dapper;
using Microsoft.Extensions.AI;

namespace AiAssistant.Api.Knowledge;

public sealed record PolicyHit(int ChunkId, int DocumentId, string Title, string? Department, int Page, string Content, float Score);

/// <summary>
/// Semantic search over the policy chunks the signed-in user is allowed to see.
///
/// Permission trimming happens BEFORE ranking: chunks from other departments are never loaded,
/// so they can't be ranked, passed to the model, or quoted. Two layers, same as tickets:
/// the WHERE clause below and Row-Level Security on dbo.DocumentChunks.
///
/// Similarity is computed in C# because LocalDB has no vector index. With a few thousand chunks this is
/// fast enough; at larger scale you'd use SQL Server 2025's VECTOR type, Azure AI Search or pgvector.
/// </summary>
public sealed class PolicySearch(
    SqlConnectionFactory db,
    IEmbeddingGenerator<string, Embedding<float>> embedder,
    AiModelInfo models,
    CurrentUser user)
{
    /// <summary>Below this, a chunk is treated as unrelated rather than "the best of a bad set".</summary>
    public const float MinimumScore = 0.5f;

    /// <summary>
    /// Only keep chunks close to the best match. If the best scores 0.72, a 0.55 chunk is probably a
    /// different topic; sending it anyway adds noise the model may wrongly quote.
    /// </summary>
    public const float MaxDistanceFromBest = 0.08f;

    public async Task<IReadOnlyList<PolicyHit>> SearchAsync(string query, int top, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        var queryVector = await embedder.GenerateVectorAsync(
            models.QueryPrefix + query, cancellationToken: cancellationToken);

        await using var connection = await db.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<ChunkRow>(new CommandDefinition(
            """
            SELECT c.Id AS ChunkId, c.DocumentId, d.Title, d.Department, c.PageNumber AS Page, c.Content, c.Embedding
            FROM dbo.DocumentChunks AS c
            JOIN dbo.Documents AS d ON d.Id = c.DocumentId
            WHERE (@isAgent = 1 OR c.Department IS NULL OR c.Department = @department)
              AND d.EmbeddingModel = @embeddingModel;   -- vectors from another model can't be compared
            """,
            new { isAgent = user.IsSupportAgent, department = user.Department, embeddingModel = models.EmbeddingModel },
            cancellationToken: cancellationToken));

        var ranked = rows
            .Select(r => new PolicyHit(r.ChunkId, r.DocumentId, r.Title, r.Department, r.Page, r.Content,
                VectorMath.CosineSimilarity(queryVector.Span, VectorMath.FromBytes(r.Embedding))))
            .Where(hit => hit.Score >= MinimumScore)
            .OrderByDescending(hit => hit.Score)
            .ToList();

        if (ranked.Count == 0)
        {
            return [];
        }

        var best = ranked[0].Score;
        return ranked
            .Where(hit => hit.Score >= best - MaxDistanceFromBest)
            .Take(top)
            .ToList();
    }

    private sealed class ChunkRow
    {
        public int ChunkId { get; set; }
        public int DocumentId { get; set; }
        public string Title { get; set; } = "";
        public string? Department { get; set; }
        public int Page { get; set; }
        public string Content { get; set; } = "";
        public byte[] Embedding { get; set; } = [];
    }
}
