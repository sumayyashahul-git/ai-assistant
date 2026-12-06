using Microsoft.Extensions.AI;

namespace AiAssistant.Api.Chat;

/// <summary>
/// One chat thread. LLMs are stateless, so "memory" is just the history we resend on every call.
/// The window is capped so prompts stay inside the model's context limit and latency stays predictable.
/// </summary>
public sealed class Conversation
{
    private readonly Lock _gate = new();
    private readonly ChatMessage _systemMessage;
    private readonly List<ChatMessage> _history = [];
    private readonly int _maxHistoryMessages;

    public Conversation(Guid id, string owner, string systemPrompt, int maxHistoryMessages)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(systemPrompt);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxHistoryMessages, 2);

        Id = id;
        Owner = owner;
        _systemMessage = new ChatMessage(ChatRole.System, systemPrompt);
        _maxHistoryMessages = maxHistoryMessages;
    }

    public Guid Id { get; }

    /// <summary>User name of the person who started this conversation. Nobody else can read or continue it.</summary>
    public string Owner { get; }

    /// <summary>
    /// Builds the full prompt (system + history + new user message) without changing stored history.
    /// History is only updated in <see cref="Commit"/> after the model answers, so a failed call leaves no orphan user message behind.
    /// </summary>
    public List<ChatMessage> BuildPrompt(ChatMessage userMessage)
    {
        lock (_gate)
        {
            var prompt = new List<ChatMessage>(_history.Count + 2) { _systemMessage };
            prompt.AddRange(_history);
            prompt.Add(userMessage);
            return prompt;
        }
    }

    /// <summary>Stores a completed exchange. Response messages can include tool calls and results once tools are added.</summary>
    public void Commit(ChatMessage userMessage, IEnumerable<ChatMessage> responseMessages)
    {
        lock (_gate)
        {
            _history.Add(userMessage);
            _history.AddRange(responseMessages);
            Trim();
        }
    }

    /// <summary>Puts back history loaded from the database (already trimmed when it was saved).</summary>
    public void Restore(IEnumerable<ChatMessage> history)
    {
        lock (_gate)
        {
            _history.Clear();
            _history.AddRange(history);
            Trim();
        }
    }

    public IReadOnlyList<ChatMessage> GetHistory()
    {
        lock (_gate)
        {
            return _history.ToArray();
        }
    }

    private void Trim()
    {
        var excess = _history.Count - _maxHistoryMessages;
        if (excess > 0)
        {
            _history.RemoveRange(0, excess);
        }

        // Never let the window start mid-exchange (on an assistant reply or a tool result):
        // a tool result without its matching tool call confuses the model.
        var firstUser = _history.FindIndex(m => m.Role == ChatRole.User);
        if (firstUser < 0)
        {
            _history.Clear();
        }
        else if (firstUser > 0)
        {
            _history.RemoveRange(0, firstUser);
        }
    }
}
