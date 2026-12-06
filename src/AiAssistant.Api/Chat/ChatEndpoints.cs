using System.Diagnostics;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text.Json;
using AiAssistant.Api.Configuration;
using AiAssistant.Api.Identity;
using AiAssistant.Api.Knowledge;
using AiAssistant.Api.Tickets;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace AiAssistant.Api.Chat;

public static class ChatEndpoints
{
    public const string RateLimitPolicy = "ai";

    private const int MaxMessageLength = 8_000;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapChatEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/chat").WithTags("Chat").RequireAuthorization();

        // Model calls are the expensive part, so only these are rate limited per user.
        group.MapPost("/", Ask).RequireRateLimiting(RateLimitPolicy);
        group.MapPost("/stream", AskStreaming).RequireRateLimiting(RateLimitPolicy);

        group.MapGet("/", ListConversations);
        group.MapGet("/{id:guid}", GetHistory);
        group.MapDelete("/{id:guid}", Delete);

        return app;
    }

    /// <summary>Waits for the full answer, then returns it with token usage, timing and policy sources.</summary>
    private static async Task<Results<Ok<AskResponse>, ValidationProblem>> Ask(
        AskRequest request,
        IChatClient chatClient,
        ConversationStore store,
        CurrentUser user,
        TicketTools tools,
        PolicyTools policies,
        IOptions<AssistantSettings> settings,
        CancellationToken cancellationToken)
    {
        if (Validate(request) is { } problem)
        {
            return problem;
        }

        var conversation = await store.GetOrCreateAsync(
            request.ConversationId, user.UserName, user.DescribeForPrompt(), cancellationToken);
        var userMessage = new ChatMessage(ChatRole.User, request.Message);
        var prompt = conversation.BuildPrompt(userMessage);

        var stopwatch = Stopwatch.StartNew();
        var response = await chatClient.GetResponseAsync(prompt, CreateOptions(settings.Value, tools, policies), cancellationToken);
        stopwatch.Stop();

        // response.Messages includes any tool calls and tool results, so the model remembers what it looked up.
        conversation.Commit(userMessage, response.Messages);
        await store.SaveAsync(conversation, cancellationToken);

        return TypedResults.Ok(new AskResponse(
            conversation.Id,
            response.Text,
            response.ModelId,
            response.Usage?.InputTokenCount,
            response.Usage?.OutputTokenCount,
            (long)stopwatch.Elapsed.TotalMilliseconds,
            policies.Sources));
    }

    /// <summary>
    /// Streams the answer as Server-Sent Events.
    /// Events: "tool" {name, arguments} when the model calls a C# tool, "token" {text} for each piece of the answer,
    /// "sources" [...] with the policy passages used (if any), then "done" {conversationId, inputTokens, outputTokens}.
    /// </summary>
    private static async Task<IResult> AskStreaming(
        AskRequest request,
        IChatClient chatClient,
        ConversationStore store,
        CurrentUser user,
        TicketTools tools,
        PolicyTools policies,
        IOptions<AssistantSettings> settings,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (Validate(request) is { } problem)
        {
            return problem;
        }

        var conversation = await store.GetOrCreateAsync(
            request.ConversationId, user.UserName, user.DescribeForPrompt(), cancellationToken);
        httpContext.Response.Headers["X-Conversation-Id"] = conversation.Id.ToString();

        return TypedResults.ServerSentEvents(StreamEvents(
            chatClient, store, conversation, request.Message,
            CreateOptions(settings.Value, tools, policies), policies, cancellationToken));
    }

    private static async IAsyncEnumerable<SseItem<string>> StreamEvents(
        IChatClient chatClient,
        ConversationStore store,
        Conversation conversation,
        string message,
        ChatOptions options,
        PolicyTools policies,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var userMessage = new ChatMessage(ChatRole.User, message);
        var prompt = conversation.BuildPrompt(userMessage);
        var updates = new List<ChatResponseUpdate>();

        await foreach (var update in chatClient.GetStreamingResponseAsync(prompt, options, cancellationToken))
        {
            updates.Add(update);

            // Show which tools the model decided to call — useful for learning and for debugging.
            foreach (var call in update.Contents.OfType<FunctionCallContent>())
            {
                yield return new SseItem<string>(
                    JsonSerializer.Serialize(new { name = call.Name, arguments = call.Arguments }, Json), "tool");
            }

            if (!string.IsNullOrEmpty(update.Text))
            {
                yield return new SseItem<string>(JsonSerializer.Serialize(new { text = update.Text }, Json), "token");
            }
        }

        // Only reached if the stream completed. If the client disconnects, the token cancels
        // and the half-finished exchange is never saved.
        var response = updates.ToChatResponse();
        conversation.Commit(userMessage, response.Messages);
        await store.SaveAsync(conversation, cancellationToken);

        // The policy passages the model was given, so the UI can show them as citations.
        if (policies.Sources.Count > 0)
        {
            yield return new SseItem<string>(JsonSerializer.Serialize(policies.Sources, Json), "sources");
        }

        yield return new SseItem<string>(
            JsonSerializer.Serialize(new
            {
                conversationId = conversation.Id,
                inputTokens = response.Usage?.InputTokenCount,
                outputTokens = response.Usage?.OutputTokenCount
            }, Json),
            "done");
    }

    private static async Task<Ok<IReadOnlyList<ConversationSummary>>> ListConversations(
        ConversationStore store, CurrentUser user, CancellationToken cancellationToken) =>
        TypedResults.Ok(await store.ListAsync(user.UserName, cancellationToken));

    private static async Task<Results<Ok<ConversationHistory>, NotFound>> GetHistory(
        Guid id, ConversationStore store, CurrentUser user, CancellationToken cancellationToken)
    {
        if (await store.GetAsync(id, user.UserName, user.DescribeForPrompt(), cancellationToken) is not { } conversation)
        {
            return TypedResults.NotFound();
        }

        // Only what a person would see: questions and final answers, not tool calls or tool results.
        var messages = conversation.GetHistory()
            .Where(m => (m.Role == ChatRole.User || m.Role == ChatRole.Assistant) && !string.IsNullOrWhiteSpace(m.Text))
            .Select(m => new HistoryMessage(m.Role.Value, m.Text))
            .ToList();

        return TypedResults.Ok(new ConversationHistory(id, messages));
    }

    private static async Task<Results<NoContent, NotFound>> Delete(
        Guid id, ConversationStore store, CurrentUser user, CancellationToken cancellationToken) =>
        await store.RemoveAsync(id, user.UserName, cancellationToken) ? TypedResults.NoContent() : TypedResults.NotFound();

    private static ChatOptions CreateOptions(AssistantSettings settings, TicketTools tools, PolicyTools policies) => new()
    {
        Temperature = settings.Temperature,
        MaxOutputTokens = settings.MaxOutputTokens,
        Tools = [.. tools.AsAITools(), policies.AsAITool()]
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
