using Microsoft.AspNetCore.Http.HttpResults;

namespace AiAssistant.Api.Tickets;

/// <summary>
/// Plain REST endpoints over the same repository the AI tools use. Handy for testing access control
/// without the model in the loop, and for the "Tickets" tab in the UI.
/// </summary>
public static class TicketEndpoints
{
    public static IEndpointRouteBuilder MapTicketEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/tickets").WithTags("Tickets").RequireAuthorization();

        group.MapGet("/", async (string? status, TicketRepository tickets, CancellationToken ct) =>
            TypedResults.Ok(await tickets.ListAsync(TicketRules.NormalizeStatus(status), ct)));

        group.MapGet("/{id:int}", async Task<Results<Ok<Ticket>, NotFound>> (int id, TicketRepository tickets, CancellationToken ct) =>
            await tickets.GetAsync(id, ct) is { } ticket ? TypedResults.Ok(ticket) : TypedResults.NotFound());

        group.MapPost("/", async Task<Results<Created<Ticket>, ValidationProblem>> (
            CreateTicketRequest request, TicketRepository tickets, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.Description))
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["ticket"] = ["Title and description are required."]
                });
            }

            var ticket = await tickets.CreateAsync(request.Title, request.Description, request.Category, request.Priority, ct);
            return TypedResults.Created($"/api/tickets/{ticket.Id}", ticket);
        });

        group.MapPatch("/{id:int}/status", async Task<Results<NoContent, NotFound, ForbidHttpResult, ValidationProblem>> (
            int id, UpdateStatusRequest request, TicketRepository tickets, CancellationToken ct) =>
        {
            if (TicketRules.NormalizeStatus(request.Status) is not { } status)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["status"] = ["Use Open, InProgress, Resolved or Closed."]
                });
            }

            return await tickets.UpdateStatusAsync(id, status, ct) switch
            {
                UpdateStatusResult.Updated => TypedResults.NoContent(),
                UpdateStatusResult.Forbidden => TypedResults.Forbid(),
                _ => TypedResults.NotFound()
            };
        });

        return app;
    }
}

public sealed record CreateTicketRequest(string Title, string Description, string Category, string Priority);

public sealed record UpdateStatusRequest(string Status);
