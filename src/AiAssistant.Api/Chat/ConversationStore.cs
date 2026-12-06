using System.Text.Json;
using AiAssistant.Api.Configuration;
using AiAssistant.Api.Database;
using Dapper;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace AiAssistant.Api.Chat;

public sealed record ConversationSummary(Guid Id, string Title, DateTime UpdatedAt);

/// <summary>
/// Saves conversations in SQL Server, so chats survive restarts and work across several app instances.
///
/// Every conversation belongs to one user, enforced twice: "AND Owner = @owner" in each query, and the
/// ConversationPolicy Row-Level Security policy keyed on SESSION_CONTEXT('UserName'). Asking for someone
/// else's conversation id behaves exactly like asking for one that doesn't exist.
/// </summary>
public sealed class ConversationStore(SqlConnectionFactory db, IOptions<AssistantSettings> options)
{
    private const int TitleLength = 80;

    /// <summary>Continues the caller's conversation if the id is theirs; otherwise starts a new one.</summary>
    /// <param name="userContext">Who the user is, appended to the system prompt.</param>
    public async Task<Conversation> GetOrCreateAsync(
        Guid? id, string owner, string userContext, CancellationToken cancellationToken)
    {
        if (id is { } existingId && await GetAsync(existingId, owner, userContext, cancellationToken) is { } existing)
        {
            return existing;
        }

        return NewConversation(Guid.CreateVersion7(), owner, userContext);
    }

    public async Task<Conversation?> GetAsync(Guid id, string owner, string userContext, CancellationToken cancellationToken)
    {
        await using var connection = await db.OpenAsync(cancellationToken);

        var exists = await connection.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COUNT(*) FROM dbo.Conversations WHERE Id = @id AND Owner = @owner;",
            new { id, owner }, cancellationToken: cancellationToken));
        if (exists == 0)
        {
            return null;
        }

        var json = await connection.QueryAsync<string>(new CommandDefinition(
            "SELECT MessageJson FROM dbo.ConversationMessages WHERE ConversationId = @id AND Owner = @owner ORDER BY Sequence;",
            new { id, owner }, cancellationToken: cancellationToken));

        var conversation = NewConversation(id, owner, userContext);
        conversation.Restore(json.Select(ConversationSerializer.Deserialize));
        return conversation;
    }

    /// <summary>The user's most recent conversations, newest first.</summary>
    public async Task<IReadOnlyList<ConversationSummary>> ListAsync(string owner, CancellationToken cancellationToken)
    {
        await using var connection = await db.OpenAsync(cancellationToken);
        var rows = await connection.QueryAsync<ConversationSummary>(new CommandDefinition(
            "SELECT TOP (20) Id, Title, UpdatedAt FROM dbo.Conversations WHERE Owner = @owner ORDER BY UpdatedAt DESC;",
            new { owner }, cancellationToken: cancellationToken));
        return rows.AsList();
    }

    /// <summary>
    /// Writes the (already trimmed) history. The window is small (MaxHistoryMessages), so replacing all
    /// rows in one transaction is simpler and safer than working out which messages changed.
    /// </summary>
    public async Task SaveAsync(Conversation conversation, CancellationToken cancellationToken)
    {
        var history = conversation.GetHistory();
        var title = history.FirstOrDefault(m => m.Role == ChatRole.User)?.Text.Trim() ?? "New conversation";
        if (title.Length > TitleLength)
        {
            title = title[..(TitleLength - 3)] + "...";
        }

        await using var connection = await db.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);

        // Title is set once, from the first question, and kept even when old messages are trimmed.
        await connection.ExecuteAsync(new CommandDefinition(
            """
            IF EXISTS (SELECT 1 FROM dbo.Conversations WHERE Id = @id AND Owner = @owner)
                UPDATE dbo.Conversations SET UpdatedAt = sysutcdatetime() WHERE Id = @id AND Owner = @owner;
            ELSE
                INSERT dbo.Conversations (Id, Owner, Title) VALUES (@id, @owner, @title);

            DELETE FROM dbo.ConversationMessages WHERE ConversationId = @id AND Owner = @owner;
            """,
            new { id = conversation.Id, owner = conversation.Owner, title },
            transaction, cancellationToken: cancellationToken));

        var rows = history.Select((message, index) => new
        {
            id = conversation.Id,
            sequence = index,
            owner = conversation.Owner,
            role = message.Role.Value,
            json = ConversationSerializer.Serialize(message)
        });

        await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT dbo.ConversationMessages (ConversationId, Sequence, Owner, Role, MessageJson)
            VALUES (@id, @sequence, @owner, @role, @json);
            """,
            rows, transaction, cancellationToken: cancellationToken));

        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<bool> RemoveAsync(Guid id, string owner, CancellationToken cancellationToken)
    {
        await using var connection = await db.OpenAsync(cancellationToken);
        var rows = await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM dbo.Conversations WHERE Id = @id AND Owner = @owner;",   // cascades to messages
            new { id, owner }, cancellationToken: cancellationToken));
        return rows > 0;
    }

    private Conversation NewConversation(Guid id, string owner, string userContext)
    {
        var settings = options.Value;
        var systemPrompt = string.IsNullOrWhiteSpace(userContext)
            ? settings.SystemPrompt
            : $"{settings.SystemPrompt}\n\n{userContext}";
        return new Conversation(id, owner, systemPrompt, settings.MaxHistoryMessages);
    }
}

/// <summary>
/// Stores messages in Microsoft.Extensions.AI's own JSON format. AIJsonUtilities.DefaultOptions knows every
/// content type (text, function calls, function results), so a reloaded conversation is identical to the original.
/// </summary>
public static class ConversationSerializer
{
    private static readonly JsonSerializerOptions Options = AIJsonUtilities.DefaultOptions;

    public static string Serialize(ChatMessage message) => JsonSerializer.Serialize(message, Options);

    public static ChatMessage Deserialize(string json) =>
        JsonSerializer.Deserialize<ChatMessage>(json, Options)
        ?? throw new InvalidOperationException("Stored message could not be read.");
}
