namespace AiAssistant.Api.Tickets;

public sealed class Ticket
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string Category { get; set; } = "";
    public string Priority { get; set; } = "";
    public string Status { get; set; } = "";
    public string Department { get; set; } = "";
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public enum UpdateStatusResult
{
    Updated,
    NotFound,
    Forbidden
}

/// <summary>Allowed values, shared by the database checks, REST endpoints, AI tools and ticket extraction.</summary>
public static class TicketRules
{
    public static readonly string[] Categories = ["Network", "Hardware", "Software", "AccountAccess", "Other"];
    public static readonly string[] Priorities = ["Low", "Medium", "High", "Critical"];
    public static readonly string[] Statuses = ["Open", "InProgress", "Resolved", "Closed"];

    public static string NormalizeCategory(string? value) => Match(Categories, value) ?? "Other";

    public static string NormalizePriority(string? value) => Match(Priorities, value) ?? "Medium";

    /// <summary>Returns null for unknown values. Accepts "in progress" as InProgress.</summary>
    public static string? NormalizeStatus(string? value) => Match(Statuses, value?.Replace(" ", ""));

    private static string? Match(string[] allowed, string? value) =>
        allowed.FirstOrDefault(a => string.Equals(a, value?.Trim(), StringComparison.OrdinalIgnoreCase));
}
