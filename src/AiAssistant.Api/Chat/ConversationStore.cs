using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using AiAssistant.Api.Configuration;
using Microsoft.Extensions.Options;

namespace AiAssistant.Api.Chat;

/// <summary>
/// In-memory store: good enough to learn with, lost on restart and not shared across instances.
/// Production version: persist to SQL Server / Redis keyed by user + conversation id.
/// </summary>
public sealed class ConversationStore(IOptions<AssistantSettings> options)
{
    private readonly ConcurrentDictionary<Guid, Conversation> _conversations = new();

    /// <summary>Unknown ids (e.g. after an API restart) start a fresh conversation with that id.</summary>
    public Conversation GetOrCreate(Guid? id)
    {
        var settings = options.Value;
        return _conversations.GetOrAdd(
            id ?? Guid.CreateVersion7(),
            key => new Conversation(key, settings.SystemPrompt, settings.MaxHistoryMessages));
    }

    public bool TryGet(Guid id, [NotNullWhen(true)] out Conversation? conversation) =>
        _conversations.TryGetValue(id, out conversation);

    public bool Remove(Guid id) => _conversations.TryRemove(id, out _);
}
