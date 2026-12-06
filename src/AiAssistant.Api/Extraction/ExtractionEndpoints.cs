using System.ComponentModel;
using AiAssistant.Api.Chat;
using AiAssistant.Api.Tickets;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.AI;

namespace AiAssistant.Api.Extraction;

/// <summary>
/// Structured output: the model must return JSON that matches a C# type, so its answer can feed
/// normal code (save to a DB, route a ticket) instead of being free text for a human to read.
/// </summary>
public static class ExtractionEndpoints
{
    public static IEndpointRouteBuilder MapExtractionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGroup("/api/extract").WithTags("Extraction")
            .MapPost("/ticket", ExtractTicket)
            .RequireAuthorization()
            .RequireRateLimiting(ChatEndpoints.RateLimitPolicy);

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
                "You convert free-text support messages into a structured IT helpdesk ticket. " +
                "Use only information in the message. Do not invent names, systems or dates. " +
                "Always write a short title. Category guide: Wi-Fi, VPN, internet or network problems are Network; " +
                "laptops, printers, monitors and devices are Hardware; application errors are Software; " +
                "logins, passwords and permissions are AccountAccess. Use Other only if nothing fits."),

            // Few-shot example: one worked input/output pair. Small models copy the pattern far more
            // reliably than they follow instructions alone.
            new(ChatRole.User, "My VPN keeps dropping every few minutes when I work from home. Not urgent but annoying."),
            new(ChatRole.Assistant,
                """{"title":"VPN drops frequently when working from home","category":"Network","priority":"Low","summary":"The user's VPN connection disconnects every few minutes while working remotely.","actionItems":["Check VPN client version and logs","Test the home network connection"]}"""),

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
        ticket.Category = TicketRules.NormalizeCategory(ticket.Category);
        ticket.Priority = TicketRules.NormalizePriority(ticket.Priority);

        // Never pass an empty title downstream: fall back to the summary, then to a placeholder.
        if (string.IsNullOrWhiteSpace(ticket.Title))
        {
            var fallback = string.IsNullOrWhiteSpace(ticket.Summary) ? "Support request" : ticket.Summary.Trim().TrimEnd('.');
            ticket.Title = fallback.Length <= 80 ? fallback : fallback[..77] + "...";
        }

        return TypedResults.Ok(ticket);
    }
}

public sealed record ExtractRequest(string Text);

public sealed class TicketSummary
{
    [Description("Short title, at most 10 words.")]
    public string Title { get; set; } = "";

    [Description("Exactly one of: Network (Wi-Fi, VPN, internet), Hardware (laptop, printer, devices), Software (applications, errors), AccountAccess (login, passwords, permissions), Other.")]
    public string Category { get; set; } = "";

    [Description("Exactly one of: Low, Medium, High, Critical.")]
    public string Priority { get; set; } = "";

    [Description("One or two sentence summary of the problem or request.")]
    public string Summary { get; set; } = "";

    [Description("Concrete next steps mentioned or clearly implied. Empty list if none.")]
    public List<string> ActionItems { get; set; } = [];
}
