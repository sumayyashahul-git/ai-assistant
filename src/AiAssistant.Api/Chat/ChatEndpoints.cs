using System.Diagnostics;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using AiAssistant.Api.Configuration;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace AiAssistant.Api.Chat;

public static class ChatEndpoints
{
    private const int MaxMessageLength = 8_000;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapChatEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/chat").WithTags("Chat");

        group.MapPost("/", Ask);
        group.MapPost("/stream", AskStreaming);
        group.MapGet("/{id:guid}", GetHistory);
        group.MapDelete("/{id:guid}", Delete);

        return app;
    }

    /// <summary>Waits for the full answer, then returns it with token usage and timing.</summary>
    private static async Task<Results<Ok<AskResponse>, ValidationProblem>> Ask(
        AskRequest request,
        IChatClient chatClient,
        ConversationStore store,
        IOptions<AssistantSettings> settings,
        CancellationToken cancellationToken)
    {
        if (Validate(request) is { } problem)
        {
            return problem;
        }

        var conversation = store.GetOrCreate(request.ConversationId);
        var userMessage = new ChatMessage(ChatRole.User, request.Message);
        var prompt = conversation.BuildPrompt(userMessage);

        var stopwatch = Stopwatch.StartNew();
        var response = await chatClient.GetResponseAsync(prompt, CreateOptions(settings.Value), cancellationToken);
        stopwatch.Stop();

        conversation.Commit(userMessage, response.Messages);

        return TypedResults.Ok(new AskResponse(
            conversation.Id,
            response.Text,
            response.ModelId,
            response.Usage?.InputTokenCount,
            response.Usage?.OutputTokenCount,
            (long)stopwatch.Elapsed.TotalMilliseconds));
    }

    /// <summary>
    /// Streams tokens as Server-Sent Events as the model produces them (what ChatGPT-style UIs do).
    /// Events: "token" {text} ... then "done" {conversationId, inputTokens, outputTokens}.
    /// </summary>
    private static IResult AskStreaming(
        AskRequest request,
        IChatClient chatClient,
        ConversationStore store,
        IOptions<AssistantSettings> settings,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (Validate(request) is { } problem)
        {
            return problem;
        }

        var conversation = store.GetOrCreate(request.ConversationId);
        httpContext.Response.Headers["X-Conversation-Id"] = conversation.Id.ToString();

        return TypedResults.ServerSentEvents(
            StreamEvents(chatClient, conversation, request.Message, CreateOptions(settings.Value), cancellationToken));
    }

    private static async IAsyncEnumerable<SseItem<string>> StreamEvents(
        IChatClient chatClient,
        Conversation conversation,
        string message,
        ChatOptions options,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var userMessage = new ChatMessage(ChatRole.User, message);
        var prompt = conversation.BuildPrompt(userMessage);
        var updates = new List<ChatResponseUpdate>();

        await foreach (var update in chatClient.GetStreamingResponseAsync(prompt, options, cancellationToken))
        {
            updates.Add(update);
            if (!string.IsNullOrEmpty(update.Text))
            {
                yield return new SseItem<string>(JsonSerializer.Serialize(new { text = update.Text }, Json), "token");
            }
        }

        // Only reached if the stream completed. If the client disconnects, the token cancels
        // and the half-finished exchange is never written to history.
        var response = updates.ToChatResponse();
        conversation.Commit(userMessage, response.Messages);

        yield return new SseItem<string>(
            JsonSerializer.Serialize(new
            {
                conversationId = conversation.Id,
                inputTokens = response.Usage?.InputTokenCount,
                outputTokens = response.Usage?.OutputTokenCount
            }, Json),
            "done");
    }

    private static Results<Ok<ConversationHistory>, NotFound> GetHistory(Guid id, ConversationStore store)
    {
        if (!store.TryGet(id, out var conversation))
        {
            return TypedResults.NotFound();
        }

        var messages = conversation.GetHistory()
            .Where(m => !string.IsNullOrWhiteSpace(m.Text))
            .Select(m => new HistoryMessage(m.Role.Value, m.Text))
            .ToList();

        return TypedResults.Ok(new ConversationHistory(id, messages));
    }

    private static Results<NoContent, NotFound> Delete(Guid id, ConversationStore store) =>
        store.Remove(id) ? TypedResults.NoContent() : TypedResults.NotFound();

    private static ChatOptions CreateOptions(AssistantSettings settings) => new()
    {
        Temperature = settings.Temperature,
        MaxOutputTokens = settings.MaxOutputTokens
    };

    private static ValidationProblem? Validate(AskRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Message))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["message"] = ["Message is required."]
            });
        }

        if (request.Message.Length > MaxMessageLength)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["message"] = [$"Message must be {MaxMessageLength} characters or fewer."]
            });
        }

        return null;
    }
}
