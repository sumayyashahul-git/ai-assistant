using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace AiAssistant.Api.Identity;

/// <summary>
/// Local development login. In production this is replaced by Entra ID (Azure AD):
/// AddMicrosoftIdentityWebApi(...) validates real company tokens, and department/role
/// come from Entra ID groups or app roles instead of the AppUsers table.
/// </summary>
public sealed class JwtSettings
{
    public const string SectionName = "Jwt";

    public string Issuer { get; set; } = "ai-assistant-dev";
    public string Audience { get; set; } = "ai-assistant";

    /// <summary>Development only. Must be at least 32 characters for HMAC-SHA256.</summary>
    public string SigningKey { get; set; } = "";

    public SymmetricSecurityKey CreateKey()
    {
        if (Encoding.UTF8.GetByteCount(SigningKey) < 32)
        {
            throw new InvalidOperationException(
                "Jwt:SigningKey must be at least 32 characters. It is set in appsettings.Development.json for local use.");
        }

        return new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SigningKey));
    }
}
