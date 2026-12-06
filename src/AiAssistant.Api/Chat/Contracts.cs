using AiAssistant.Api.Knowledge;

namespace AiAssistant.Api.Chat;

// Named Ask*/History* on purpose: Microsoft.Extensions.AI already has ChatResponse and
// OllamaSharp has ChatRequest, so reusing those names causes ambiguous references.

public sealed record AskRequest(Guid? ConversationId, string Message);

public sealed record AskResponse(
    Guid ConversationId,
    string Reply,
    string? Model,
    long? InputTokens,
    long? OutputTokens,
    long ElapsedMs,
    IReadOnlyList<PolicySource> Sources);

public sealed record HistoryMessage(string Role, string Text);

public sealed record ConversationHistory(Guid ConversationId, IReadOnlyList<HistoryMessage> Messages);
