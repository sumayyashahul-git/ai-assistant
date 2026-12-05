using System.Reflection;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.Data.SqlClient;

namespace AiAssistant.Api.Database;

/// <summary>
/// Development convenience: creates the database if missing and runs Schema.sql (idempotent).
/// In production, schema changes would go through a migration tool in the deployment pipeline instead.
/// </summary>
public static partial class DatabaseInitializer
{
    public static async Task InitializeAsync(string connectionString, ILogger logger, CancellationToken cancellationToken = default)
    {
        var databaseName = new SqlConnectionStringBuilder(connectionString).InitialCatalog;
        if (!SafeName().IsMatch(databaseName))
        {
            throw new InvalidOperationException($"Database name '{databaseName}' must be letters, digits or underscores.");
        }

        var master = new SqlConnectionStringBuilder(connectionString) { InitialCatalog = "master" };
        await using (var connection = new SqlConnection(master.ConnectionString))
        {
            await connection.OpenAsync(cancellationToken);
            await connection.ExecuteAsync(new CommandDefinition(
                $"IF DB_ID(@name) IS NULL CREATE DATABASE [{databaseName}];",
                new { name = databaseName },
                cancellationToken: cancellationToken));
        }

        await using (var connection = new SqlConnection(connectionString))
        {
            await connection.OpenAsync(cancellationToken);
            foreach (var batch in SplitBatches(ReadSchemaScript()))
            {
                await connection.ExecuteAsync(new CommandDefinition(batch, cancellationToken: cancellationToken));
            }
        }

        logger.LogInformation("Database {Database} is ready.", databaseName);
    }

    private static string ReadSchemaScript()
    {
        const string resourceName = "AiAssistant.Api.Database.Schema.sql";
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Embedded resource {resourceName} not found.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static IEnumerable<string> SplitBatches(string script) =>
        GoSeparator().Split(script).Where(batch => !string.IsNullOrWhiteSpace(batch));

    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex GoSeparator();

    [GeneratedRegex("^[A-Za-z0-9_]+$")]
    private static partial Regex SafeName();
}
