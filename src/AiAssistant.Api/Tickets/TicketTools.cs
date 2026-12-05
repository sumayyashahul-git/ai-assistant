using System.ComponentModel;
using System.Text;
using Microsoft.Extensions.AI;

namespace AiAssistant.Api.Tickets;

/// <summary>
/// C# methods the model is allowed to call (function calling).
///
/// How it works: the tool names, descriptions and parameter schemas are sent to the model with the prompt.
/// When the model decides it needs data, it replies with "call get_ticket(ticketId: 1004)" instead of text.
/// FunctionInvokingChatClient (UseFunctionInvocation in Program.cs) runs the C# method, sends the result
/// back to the model, and the model writes the final answer from that result.
///
/// Security: the model only chooses the arguments it can see here (ticket number, status...). Who the user
/// is, and which department they belong to, comes from the login token inside TicketRepository.
/// Results are plain text because small local models read short text more reliably than large JSON.
/// </summary>
public sealed class TicketTools(TicketRepository tickets)
{
    public IList<AITool> AsAITools() =>
    [
        AIFunctionFactory.Create(GetTicketAsync, name: "get_ticket"),
        AIFunctionFactory.Create(ListTicketsAsync, name: "list_tickets"),
        AIFunctionFactory.Create(CreateTicketAsync, name: "create_ticket"),
        AIFunctionFactory.Create(UpdateTicketStatusAsync, name: "update_ticket_status")
    ];

    [Description("Gets one helpdesk ticket by its ticket number, including status, priority and who raised it.")]
    private async Task<string> GetTicketAsync(
        [Description("The ticket number, for example 1004.")] int ticketId,
        CancellationToken cancellationToken)
    {
        var ticket = await tickets.GetAsync(ticketId, cancellationToken);

        // Same message for "doesn't exist" and "no access", so the model can't reveal that a ticket exists.
        return ticket is null
            ? $"No ticket {ticketId} was found that this user is allowed to see."
            : Describe(ticket, includeDescription: true);
    }

    [Description("Lists the most recent tickets the signed-in user is allowed to see. Optionally filter by status.")]
    private async Task<string> ListTicketsAsync(
        [Description("Optional status filter: Open, InProgress, Resolved or Closed. Leave empty for all.")] string? status = null,
        CancellationToken cancellationToken = default)
    {
        var normalized = TicketRules.NormalizeStatus(status);
        var list = await tickets.ListAsync(normalized, cancellationToken);
        if (list.Count == 0)
        {
            return normalized is null ? "No tickets found." : $"No {normalized} tickets found.";
        }

        var text = new StringBuilder($"{list.Count} ticket(s):\n");
        foreach (var ticket in list)
        {
            text.AppendLine(Describe(ticket, includeDescription: false));
        }
        return text.ToString();
    }

    [Description("Creates a new helpdesk ticket for the signed-in user. Only use when the user asks to raise, log or create a ticket.")]
    private async Task<string> CreateTicketAsync(
        [Description("Short title, at most 10 words.")] string title,
        [Description("What the problem is, in the user's words.")] string description,
        [Description("One of: Network, Hardware, Software, AccountAccess, Other.")] string category,
        [Description("One of: Low, Medium, High, Critical.")] string priority,
        CancellationToken cancellationToken)
    {
        var ticket = await tickets.CreateAsync(title, description, category, priority, cancellationToken);
        return $"Created ticket {ticket.Id}: {ticket.Title} ({ticket.Category}, {ticket.Priority} priority, status {ticket.Status}).";
    }

    [Description("Changes the status of a ticket. Only IT support agents are allowed to do this.")]
    private async Task<string> UpdateTicketStatusAsync(
        [Description("The ticket number, for example 1004.")] int ticketId,
        [Description("New status: Open, InProgress, Resolved or Closed.")] string status,
        CancellationToken cancellationToken)
    {
        var normalized = TicketRules.NormalizeStatus(status);
        if (normalized is null)
        {
            return $"'{status}' is not a valid status. Use Open, InProgress, Resolved or Closed.";
        }

        return await tickets.UpdateStatusAsync(ticketId, normalized, cancellationToken) switch
        {
            UpdateStatusResult.Updated => $"Ticket {ticketId} is now {normalized}.",
            UpdateStatusResult.Forbidden => "Not allowed: only IT support agents can change a ticket's status.",
            _ => $"No ticket {ticketId} was found that this user is allowed to see."
        };
    }

    private static string Describe(Ticket t, bool includeDescription) =>
        $"Ticket {t.Id}: {t.Title} | Status: {t.Status} | Priority: {t.Priority} | Category: {t.Category} | " +
        $"Department: {t.Department} | Raised by {t.CreatedBy} on {t.CreatedAt:yyyy-MM-dd}" +
        (includeDescription ? $" | Details: {t.Description}" : "");
}
