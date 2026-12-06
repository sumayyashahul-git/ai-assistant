using System.Security.Cryptography;
using AiAssistant.Api.Configuration;
using AiAssistant.Api.Database;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.AI;
using UglyToad.PdfPig;

namespace AiAssistant.Api.Knowledge;

/// <summary>
/// The "R" in RAG starts here: read PDFs → split into chunks → embed each chunk → store in SQL Server.
///
/// Folder = permission: Documents/All/*.pdf is visible to everyone, Documents/Finance/*.pdf only to
/// Finance (and IT support agents), and so on. Unchanged files (same SHA-256 hash) are skipped,
/// so restarting the app is fast.
/// </summary>
public sealed class DocumentIngestor(
    DatabaseOptions db,
    IEmbeddingGenerator<string, Embedding<float>> embedder,
    AiModelInfo models,
    ILogger<DocumentIngestor> logger)
{
    public const string EveryoneFolder = "All";

    public async Task IngestFolderAsync(string root, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(root))
        {
            logger.LogWarning("No documents folder at {Root}; skipping ingestion.", root);
            return;
        }

        await using var connection = new SqlConnection(db.ConnectionString);
        await connection.OpenAsync(cancellationToken);

        // Ingestion is a system job, not a user: it acts with the support-agent role so
        // Row-Level Security lets it see and replace every document.
        await connection.ExecuteAsync(new CommandDefinition(
            "EXEC sp_set_session_context @key = N'Role', @value = N'SupportAgent';",
            cancellationToken: cancellationToken));

        var files = Directory.GetFiles(root, "*.pdf", SearchOption.AllDirectories);
        int ingested = 0, unchanged = 0, chunks = 0;

        foreach (var path in files)
        {
            var relativePath = Path.GetRelativePath(root, path).Replace('\\', '/');
            var folder = relativePath.Contains('/') ? relativePath[..relativePath.IndexOf('/')] : EveryoneFolder;
            string? department = folder.Equals(EveryoneFolder, StringComparison.OrdinalIgnoreCase) ? null : folder;

            var hash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path, cancellationToken)));
            // Skip only if the file AND the embedding model are unchanged.
            var existing = await connection.QuerySingleOrDefaultAsync<StoredVersion>(new CommandDefinition(
                "SELECT ContentHash, EmbeddingModel FROM dbo.Documents WHERE FileName = @relativePath;",
                new { relativePath }, cancellationToken: cancellationToken));

            if (existing is not null && existing.ContentHash == hash && existing.EmbeddingModel == models.EmbeddingModel)
            {
                unchanged++;
                continue;
            }

            var (title, pages) = ReadPdf(path);
            var pieces = pages
                .SelectMany(page => TextChunker.Chunk(page.Text).Select((text, index) => (page.Number, index, text)))
                .ToList();

            // One batched call: Ollama embeds all chunks of the document together.
            var embeddings = await embedder.GenerateAsync(
                pieces.Select(p => models.DocumentPrefix + p.text), cancellationToken: cancellationToken);

            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);

            await connection.ExecuteAsync(new CommandDefinition(
                "DELETE FROM dbo.Documents WHERE FileName = @relativePath;",   // cascades to old chunks
                new { relativePath }, transaction, cancellationToken: cancellationToken));

            var documentId = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
                """
                INSERT dbo.Documents (FileName, Title, Department, ContentHash, Pages, EmbeddingModel)
                OUTPUT INSERTED.Id
                VALUES (@relativePath, @title, @department, @hash, @pageCount, @embeddingModel);
                """,
                new { relativePath, title, department, hash, pageCount = pages.Count, embeddingModel = models.EmbeddingModel },
                transaction, cancellationToken: cancellationToken));

            for (var i = 0; i < pieces.Count; i++)
            {
                await connection.ExecuteAsync(new CommandDefinition(
                    """
                    INSERT dbo.DocumentChunks (DocumentId, Department, PageNumber, ChunkIndex, Content, Embedding)
                    VALUES (@documentId, @department, @page, @chunkIndex, @content, @embedding);
                    """,
                    new
                    {
                        documentId,
                        department,
                        page = pieces[i].Number,
                        chunkIndex = pieces[i].index,
                        content = pieces[i].text,
                        embedding = VectorMath.ToBytes(embeddings[i].Vector.Span)
                    },
                    transaction, cancellationToken: cancellationToken));
            }

            await transaction.CommitAsync(cancellationToken);
            ingested++;
            chunks += pieces.Count;
            logger.LogInformation("Ingested {File}: {Pages} page(s), {Chunks} chunk(s), visible to {Audience}.",
                relativePath, pages.Count, pieces.Count, department ?? "everyone");
        }

        logger.LogInformation("Documents ready: {Ingested} ingested ({Chunks} chunks), {Unchanged} unchanged.",
            ingested, chunks, unchanged);
    }

    private static (string Title, List<(int Number, string Text)> Pages) ReadPdf(string path)
    {
        using var pdf = PdfDocument.Open(path);
        var title = string.IsNullOrWhiteSpace(pdf.Information.Title)
            ? Path.GetFileNameWithoutExtension(path).Replace('-', ' ')
            : pdf.Information.Title.Trim();

        var pages = pdf.GetPages()
            .Select(page => (page.Number, Text: string.Join(' ', page.GetWords().Select(w => w.Text))))
            .Where(page => !string.IsNullOrWhiteSpace(page.Text))
            .ToList();

        return (title, pages);
    }

    private sealed class StoredVersion
    {
        public string ContentHash { get; set; } = "";
        public string EmbeddingModel { get; set; } = "";
    }
}
