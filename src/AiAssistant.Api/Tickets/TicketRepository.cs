using AiAssistant.Api.Database;
using AiAssistant.Api.Identity;
using Dapper;

namespace AiAssistant.Api.Tickets;

/// <summary>
/// All ticket data access. Used by both the REST endpoints and the AI tools, so the same rules apply
/// whether a person clicks a button or the model calls a tool.
///
/// Two layers of access control:
///   1. The explicit WHERE filter below (application layer).
///   2. SQL Server Row-Level Security via SESSION_CONTEXT (database layer) — still protects the data
///      if a future query forgets the filter.
/// </summary>
public sealed class TicketRepository(SqlConnectionFactory db, CurrentUser user)
{
    private const string Columns =
        "Id, Title, Description, Category, Priority, Status, Department, CreatedBy, CreatedAt, UpdatedAt";

    private const string AccessFilter = "(@isAgent = 1 OR Department = @department)";

    public async Task<Ticket?> GetAsync(int id, CancellationToken cancellationToken)
    {
        await using var connection = await db.OpenAsync(cancellationToken);
        return await connection.QuerySingleOrDefaultAsync<Ticket>(new CommandDefinition(
            $"SELECT {Columns} FROM dbo.Tickets WHERE Id = @id AND {AccessFilter};",
            new { id, isAgent = user.IsSupportAgent, department = user.Department },
            cancellationToken: cancellationToken));
    }

    public async Task<IReadOnlyList<Ticket>> ListAsync(string? status, CancellationToken cancellationToken)
    {
        await using var connection = await db.OpenAsync(cancellationToken);
        var tickets = await connection.QueryAsync<Ticket>(new CommandDefinition(
            $"""
            SELECT TOP (20) {Columns}
            FROM dbo.Tickets
            WHERE {AccessFilter}
              AND (@status IS NULL OR Status = @status)
            ORDER BY CreatedAt DESC;
            """,
            new { status, isAgent = user.IsSupportAgent, department = user.Department },
            cancellationToken: cancellationToken));
        return tickets.AsList();
    }

    /// <summary>Department and creator always come from the signed-in user, never from input.</summary>
    public async Task<Ticket> CreateAsync(
        string title, string description, string category, string priority, CancellationToken cancellationToken)
    {
        await using var connection = await db.OpenAsync(cancellationToken);
        return await connection.QuerySingleAsync<Ticket>(new CommandDefinition(
            """
            INSERT dbo.Tickets (Title, Description, Category, Priority, Department, CreatedBy)
            OUTPUT INSERTED.Id, INSERTED.Title, INSERTED.Description, INSERTED.Category, INSERTED.Priority,
                   INSERTED.Status, INSERTED.Department, INSERTED.CreatedBy, INSERTED.CreatedAt, INSERTED.UpdatedAt
            VALUES (@title, @description, @category, @priority, @department, @createdBy);
            """,
            new
            {
                title = Truncate(title, 200),
                description = Truncate(description, 2000),
                category = TicketRules.NormalizeCategory(category),
                priority = TicketRules.NormalizePriority(priority),
                department = user.Department,
                createdBy = user.UserName
            },
            cancellationToken: cancellationToken));
    }

    /// <summary>Business rule: only IT support agents may change a ticket's status.</summary>
    public async Task<UpdateStatusResult> UpdateStatusAsync(int id, string status, CancellationToken cancellationToken)
    {
        if (!user.IsSupportAgent)
        {
            return UpdateStatusResult.Forbidden;
        }

        await using var connection = await db.OpenAsync(cancellationToken);
        var rows = await connection.ExecuteAsync(new CommandDefinition(
            "UPDATE dbo.Tickets SET Status = @status, UpdatedAt = sysutcdatetime() WHERE Id = @id;",
            new { id, status },
            cancellationToken: cancellationToken));

        return rows == 0 ? UpdateStatusResult.NotFound : UpdateStatusResult.Updated;
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max];
}
