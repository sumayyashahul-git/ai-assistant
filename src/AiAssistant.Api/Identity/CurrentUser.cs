using System.Security.Claims;

namespace AiAssistant.Api.Identity;

/// <summary>
/// The signed-in user, read from the validated JWT. This is the single source of truth for
/// "who is asking" — the AI model can never change it.
/// </summary>
public sealed class CurrentUser(IHttpContextAccessor httpContextAccessor)
{
    public const string SupportAgentRole = "SupportAgent";

    private ClaimsPrincipal Principal =>
        httpContextAccessor.HttpContext?.User is { Identity.IsAuthenticated: true } principal
            ? principal
            : throw new InvalidOperationException("No signed-in user.");

    public string UserName => Claim(AppClaims.UserName);
    public string DisplayName => Claim(AppClaims.DisplayName);
    public string Department => Claim(AppClaims.Department);
    public string Role => Claim(AppClaims.Role);
    public bool IsSupportAgent => Role == SupportAgentRole;

    /// <summary>Added to the system prompt so the assistant knows who it is talking to.</summary>
    public string DescribeForPrompt() =>
        $"The signed-in user is {DisplayName} ({Role}, {Department} department). " +
        (IsSupportAgent
            ? "This user is an IT support agent and can see and update tickets from every department."
            : $"This user can only see tickets from the {Department} department.");

    private string Claim(string type) =>
        Principal.FindFirstValue(type) ?? throw new InvalidOperationException($"Token is missing the '{type}' claim.");
}

public static class AppClaims
{
    public const string UserName = "sub";
    public const string DisplayName = "name";
    public const string Department = "department";
    public const string Role = "role";
}
