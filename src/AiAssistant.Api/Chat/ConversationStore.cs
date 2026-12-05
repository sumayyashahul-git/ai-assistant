using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using AiAssistant.Api.Configuration;
using Microsoft.Extensions.Options;

namespace AiAssistant.Api.Chat;

/// <summary>
/// In-memory store: good enough to learn with, lost on restart and not shared across instances.
/// Production version: persist to SQL Server / Redis keyed by user + conversation id.
///
/// Every conversation belongs to one user. Asking for someone else's conversation id behaves exactly
/// like asking for one that doesn't exist, so ids can't be used to read other people's chats.
/// </summary>
public sealed class ConversationStore(IOptions<AssistantSettings> options)
{
    private readonly ConcurrentDictionary<Guid, Conversation> _conversations = new();

    /// <summary>
    /// Continues the caller's conversation if the id is theirs; otherwise starts a new one with a server-generated id.
    /// </summary>
    /// <param name="userContext">Who the user is, appended to the system prompt.</param>
    public Conversation GetOrCreate(Guid? id, string owner, string userContext)
    {
        if (id is { } existingId && TryGet(existingId, owner, out var existing))
        {
            return existing;
        }

        var settings = options.Value;
        var systemPrompt = string.IsNullOrWhiteSpace(userContext)
            ? settings.SystemPrompt
            : $"{settings.SystemPrompt}\n\n{userContext}";

        var conversation = new Conversation(Guid.CreateVersion7(), owner, systemPrompt, settings.MaxHistoryMessages);
        _conversations[conversation.Id] = conversation;
        return conversation;
    }

    public bool TryGet(Guid id, string owner, [NotNullWhen(true)] out Conversation? conversation)
    {
        if (_conversations.TryGetValue(id, out var found) && found.Owner == owner)
        {
            conversation = found;
            return true;
        }

        conversation = null;
        return false;
    }

    public bool Remove(Guid id, string owner) =>
        TryGet(id, owner, out _) && _conversations.TryRemove(id, out _);
}
