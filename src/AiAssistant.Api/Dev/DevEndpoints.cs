using System.Security.Claims;
using AiAssistant.Api.Database;
using AiAssistant.Api.Identity;
using Dapper;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace AiAssistant.Api.Dev;

/// <summary>
/// Development-only helpers, mapped only when ASPNETCORE_ENVIRONMENT=Development.
/// They let you "log in" as a demo user without a real identity provider.
/// </summary>
public static class DevEndpoints
{
    public static IEndpointRouteBuilder MapDevEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/dev").WithTags("Dev");

        group.MapGet("/users", async (DatabaseOptions db, CancellationToken ct) =>
        {
            await using var connection = new SqlConnection(db.ConnectionString);
            var users = await connection.QueryAsync<DemoUser>(new CommandDefinition(
                "SELECT UserName, DisplayName, Department, Role FROM dbo.AppUsers ORDER BY UserName;",
                cancellationToken: ct));
            return TypedResults.Ok(users);
        });

        // Issues a signed JWT for a demo user — the same kind of token a real identity provider would issue.
        group.MapPost("/token", async Task<Results<Ok<TokenResponse>, NotFound>> (
            TokenRequest request, DatabaseOptions db, IOptions<JwtSettings> jwtOptions, CancellationToken ct) =>
        {
            await using var connection = new SqlConnection(db.ConnectionString);
            var user = await connection.QuerySingleOrDefaultAsync<DemoUser>(new CommandDefinition(
                "SELECT UserName, DisplayName, Department, Role FROM dbo.AppUsers WHERE UserName = @userName;",
                new { request.UserName },
                cancellationToken: ct));

            if (user is null)
            {
                return TypedResults.NotFound();
            }

            var jwt = jwtOptions.Value;
            var token = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = jwt.Issuer,
                Audience = jwt.Audience,
                Expires = DateTime.UtcNow.AddHours(8),
                Subject = new ClaimsIdentity(new Claim[]
                {
                    new Claim(AppClaims.UserName, user.UserName),
                    new Claim(AppClaims.DisplayName, user.DisplayName),
                    new Claim(AppClaims.Department, user.Department),
                    new Claim(AppClaims.Role, user.Role)
                }),
                SigningCredentials = new SigningCredentials(jwt.CreateKey(), SecurityAlgorithms.HmacSha256)
            });

            return TypedResults.Ok(new TokenResponse(token, user));
        });

        // Proves Row-Level Security: this query has NO WHERE clause, yet SQL Server
        // only returns the signed-in user's department (or everything for IT support agents).
        group.MapGet("/rls-check", async (SqlConnectionFactory factory, CurrentUser user, CancellationToken ct) =>
        {
            await using var connection = await factory.OpenAsync(ct);
            var counts = await connection.QueryAsync<DepartmentCount>(new CommandDefinition(
                "SELECT Department, COUNT(*) AS Tickets FROM dbo.Tickets GROUP BY Department ORDER BY Department;",
                cancellationToken: ct));

            return TypedResults.Ok(new
            {
                signedInAs = $"{user.DisplayName} ({user.Role}, {user.Department})",
                query = "SELECT Department, COUNT(*) FROM dbo.Tickets GROUP BY Department  -- no WHERE clause",
                visibleToThisUser = counts
            });
        }).RequireAuthorization();

        return app;
    }
}

public sealed class DemoUser
{
    public string UserName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Department { get; set; } = "";
    public string Role { get; set; } = "";
}

public sealed class DepartmentCount
{
    public string Department { get; set; } = "";
    public int Tickets { get; set; }
}

public sealed record TokenRequest(string UserName);

public sealed record TokenResponse(string Token, DemoUser User);
