using AiAssistant.Api.Chat;
using AiAssistant.Api.Configuration;
using AiAssistant.Api.Database;
using AiAssistant.Api.Dev;
using AiAssistant.Api.Extraction;
using AiAssistant.Api.Health;
using AiAssistant.Api.Identity;
using AiAssistant.Api.Infrastructure;
using AiAssistant.Api.Tickets;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using OllamaSharp;

var builder = WebApplication.CreateBuilder(args);

// ---- Configuration (validated at startup, so a bad appsettings fails fast) ----
builder.Services.AddOptions<OllamaSettings>()
    .Bind(builder.Configuration.GetSection(OllamaSettings.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddOptions<AssistantSettings>()
    .Bind(builder.Configuration.GetSection(AssistantSettings.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.Configure<JwtSettings>(builder.Configuration.GetSection(JwtSettings.SectionName));

var connectionString = builder.Configuration.GetConnectionString("AiAssistant")
    ?? throw new InvalidOperationException("Connection string 'AiAssistant' is missing from appsettings.json.");
builder.Services.AddSingleton(new DatabaseOptions(connectionString));

// ---- Authentication: who is calling? ----
// Development uses locally signed demo tokens (see Dev/DevEndpoints.cs).
// Production would swap this for Entra ID: AddMicrosoftIdentityWebApi(...).
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        var jwt = builder.Configuration.GetSection(JwtSettings.SectionName).Get<JwtSettings>() ?? new JwtSettings();
        options.MapInboundClaims = false;   // keep claim names as-is: "sub", "department", "role"
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = jwt.CreateKey(),
            NameClaimType = AppClaims.DisplayName,
            RoleClaimType = AppClaims.Role
        };
    });
builder.Services.AddAuthorization();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<CurrentUser>();

// ---- Data access and AI tools (scoped: one per request, tied to the signed-in user) ----
builder.Services.AddScoped<SqlConnectionFactory>();
builder.Services.AddScoped<TicketRepository>();
builder.Services.AddScoped<TicketTools>();

// ---- Ollama client ----
// Registered as its concrete type for Ollama-specific calls (listing/pulling models).
// One long-lived HttpClient for a singleton is fine; it is not recreated per request.
builder.Services.AddSingleton(sp =>
{
    var settings = sp.GetRequiredService<IOptions<OllamaSettings>>().Value;
    var http = new HttpClient
    {
        BaseAddress = new Uri(settings.Endpoint),
        Timeout = TimeSpan.FromSeconds(settings.TimeoutSeconds)
    };
    return new OllamaApiClient(http, settings.ChatModel);
});

// ---- Provider-agnostic chat pipeline ----
// The rest of the app depends only on IChatClient. Swapping Ollama for Azure OpenAI or Claude later
// means changing this one registration, not the endpoints.
// Each Use* call wraps the client in middleware, like ASP.NET Core middleware around a request.
builder.Services.AddChatClient(sp => sp.GetRequiredService<OllamaApiClient>())
    .UseFunctionInvocation()   // runs the C# tools the model asks for (Tickets/TicketTools.cs)
    .UseLogging();             // logs every model call; set "Microsoft.Extensions.AI" to Trace to see full prompts

builder.Services.AddSingleton<ConversationStore>();

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<LlmUpstreamExceptionHandler>();

var app = builder.Build();

app.UseExceptionHandler();

app.UseDefaultFiles();   // "/" serves wwwroot/index.html (the chat page)
app.UseStaticFiles();

app.UseAuthentication();
app.UseAuthorization();

app.MapHealthEndpoints();
app.MapChatEndpoints();
app.MapExtractionEndpoints();
app.MapTicketEndpoints();

if (app.Environment.IsDevelopment())
{
    // Creates the LocalDB database, tables, demo data and Row-Level Security policy if missing.
    await DatabaseInitializer.InitializeAsync(connectionString, app.Logger);
    app.MapDevEndpoints();
}

app.Run();

// Lets integration tests use WebApplicationFactory<Program> later.
public partial class Program;
