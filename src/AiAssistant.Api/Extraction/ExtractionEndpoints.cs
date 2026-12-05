using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.AI;

namespace AiAssistant.Api.Extraction;

/// <summary>
/// Structured output: the model must return JSON that matches a C# type, so its answer can feed
/// normal code (save to a DB, route a ticket) instead of being free text for a human to read.
/// </summary>
public static class ExtractionEndpoints
{
    private static readonly HashSet<string> Categories =
        new(["Bug", "FeatureRequest", "Question", "AccessRequest", "Other"], StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> Priorities =
        new(["Low", "Medium", "High", "Critical"], StringComparer.OrdinalIgnoreCase);

    public static IEndpointRouteBuilder MapExtractionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGroup("/api/extract").WithTags("Extraction")
            .MapPost("/ticket", ExtractTicket);

        return app;
    }

    private static async Task<Results<Ok<TicketSummary>, ValidationProblem, ProblemHttpResult>> ExtractTicket(
        ExtractRequest request,
        IChatClient chatClient,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Text))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["text"] = ["Text is required."]
            });
        }

        List<ChatMessage> messages =
        [
            new(ChatRole.System,
                "You convert free-text support messages into a structured ticket. " +
                "Use only information in the message. Do not invent names, systems or dates."),
            new(ChatRole.User, request.Text)
        ];

        // GetResponseAsync<T> generates a JSON schema from TicketSummary (including the
        // [Description] attributes), asks the model to follow it, and deserializes the reply.
        var response = await chatClient.GetResponseAsync<TicketSummary>(
            messages,
            new ChatOptions { Temperature = 0 },
            cancellationToken: cancellationToken);

        // Never trust model output blindly: it can still return malformed or off-schema JSON.
        if (!response.TryGetResult(out var ticket))
        {
            return TypedResults.Problem(
                title: "The model returned output that did not match the expected schema.",
                detail: response.Text,
                statusCode: StatusCodes.Status502BadGateway);
        }

        // Small models sometimes ignore the allowed values, so normalise rather than pass junk downstream.
        if (!Categories.Contains(ticket.Category)) ticket.Category = "Other";
        if (!Priorities.Contains(ticket.Priority)) ticket.Priority = "Medium";

        return TypedResults.Ok(ticket);
    }
}

public sealed record ExtractRequest(string Text);

public sealed class TicketSummary
{
    [Description("Short title, at most 10 words.")]
    public string Title { get; set; } = "";

    [Description("Exactly one of: Bug, FeatureRequest, Question, AccessRequest, Other.")]
    public string Category { get; set; } = "";

    [Description("Exactly one of: Low, Medium, High, Critical.")]
    public string Priority { get; set; } = "";

    [Description("One or two sentence summary of the problem or request.")]
    public string Summary { get; set; } = "";

    [Description("Concrete next steps mentioned or clearly implied. Empty list if none.")]
    public List<string> ActionItems { get; set; } = [];
}
