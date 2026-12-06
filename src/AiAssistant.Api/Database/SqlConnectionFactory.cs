using AiAssistant.Api.Identity;
using Dapper;
using Microsoft.Data.SqlClient;

namespace AiAssistant.Api.Database;

public sealed record DatabaseOptions(string ConnectionString);

/// <summary>
/// Opens SQL connections that carry the signed-in user's identity into SQL Server.
/// Row-Level Security reads SESSION_CONTEXT, so even a query with no WHERE clause
/// only returns rows this user is allowed to see.
/// </summary>
public sealed class SqlConnectionFactory(DatabaseOptions options, CurrentUser user)
{
    public async Task<SqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);

        // Values come from the validated login token, never from the AI model or the request body.
        // (Production hardening: @read_only = 1 so nothing later on this connection can change them.)
        await connection.ExecuteAsync(new CommandDefinition(
            """
            EXEC sp_set_session_context @key = N'UserName', @value = @userName;
            EXEC sp_set_session_context @key = N'Department', @value = @department;
            EXEC sp_set_session_context @key = N'Role', @value = @role;
            """,
            new { userName = user.UserName, department = user.Department, role = user.Role },
            cancellationToken: cancellationToken));

        return connection;
    }
}
