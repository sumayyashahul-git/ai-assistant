using System.Security.Claims;
using System.Threading.RateLimiting;
using AiAssistant.Api.Chat;
using AiAssistant.Api.Configuration;
using AiAssistant.Api.Database;
using AiAssistant.Api.Dev;
using AiAssistant.Api.Extraction;
using AiAssistant.Api.Health;
using AiAssistant.Api.Identity;
using AiAssistant.Api.Infrastructure;
using AiAssistant.Api.Knowledge;
using AiAssistant.Api.Tickets;
using Azure;
using Azure.AI.OpenAI;
using Azure.Identity;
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

var features = builder.Configuration.GetSection(FeatureSettings.SectionName).Get<FeatureSettings>() ?? new FeatureSettings();
var rateLimits = builder.Configuration.GetSection(RateLimitSettings.SectionName).Get<RateLimitSettings>() ?? new RateLimitSettings();

var connectionString = builder.Configuration.GetConnectionString("AiAssistant")
    ?? throw new InvalidOperationException("Connection string 'AiAssistant' is missing from appsettings.json.");
builder.Services.AddSingleton(new DatabaseOptions(connectionString));

// ---- Authentication: who is calling? ----
// The demo uses locally signed tokens for fictional users (see Dev/DevEndpoints.cs).
// A real company deployment would swap this for Entra ID: AddMicrosoftIdentityWebApi(...).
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

// ---- Rate limiting: each user gets N model calls per minute ----
// Stops one user (or a script) from running up a cloud AI bill or starving everyone else of a local model.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy(ChatEndpoints.RateLimitPolicy, httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.User.FindFirstValue(AppClaims.UserName)
                ?? httpContext.Connection.RemoteIpAddress?.ToString()
                ?? "anonymous",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = rateLimits.AiRequestsPerMinute,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.ContentType = "application/problem+json";
        await context.HttpContext.Response.WriteAsJsonAsync(new
        {
            status = 429,
            title = "Too many requests.",
            detail = $"You can send {rateLimits.AiRequestsPerMinute} AI requests per minute. Wait a moment and try again."
        }, cancellationToken);
    };
});

// ---- Data access and AI tools (scoped: one per request, tied to the signed-in user) ----
builder.Services.AddScoped<SqlConnectionFactory>();
builder.Services.AddScoped<ConversationStore>();
builder.Services.AddScoped<TicketRepository>();
builder.Services.AddScoped<TicketTools>();
builder.Services.AddScoped<PolicySearch>();
builder.Services.AddScoped<PolicyTools>();
builder.Services.AddSingleton<DocumentIngestor>();

// ---- AI provider: Ollama locally, Azure OpenAI in the cloud ----
// Everything else depends only on IChatClient and IEmbeddingGenerator, so switching provider is a
// configuration change ("AI:Provider"), not a code change.
var ai = builder.Configuration.GetSection(AiSettings.SectionName).Get<AiSettings>() ?? new AiSettings();
var ollama = builder.Configuration.GetSection(OllamaSettings.SectionName).Get<OllamaSettings>() ?? new OllamaSettings();

// The Ollama client is always registered (the health check uses it); it only makes calls when Ollama is the provider.
builder.Services.AddSingleton(_ => new OllamaApiClient(
    new HttpClient { BaseAddress = new Uri(ollama.Endpoint), Timeout = TimeSpan.FromSeconds(ollama.TimeoutSeconds) },
    ollama.ChatModel));

ChatClientBuilder chatPipeline;
if (ai.Provider == AiProvider.AzureOpenAI)
{
    var azure = builder.Configuration.GetSection(AzureOpenAISettings.SectionName).Get<AzureOpenAISettings>() ?? new AzureOpenAISettings();
    if (!Uri.TryCreate(azure.Endpoint, UriKind.Absolute, out var endpoint))
    {
        throw new InvalidOperationException("AzureOpenAI:Endpoint must be set when AI:Provider is AzureOpenAI.");
    }

    // With no API key, DefaultAzureCredential uses the App Service's managed identity: no secret to store or leak.
    var azureClient = string.IsNullOrWhiteSpace(azure.ApiKey)
        ? new AzureOpenAIClient(endpoint, new DefaultAzureCredential())
        : new AzureOpenAIClient(endpoint, new AzureKeyCredential(azure.ApiKey));

    builder.Services.AddSingleton(new AiModelInfo(AiProvider.AzureOpenAI, azure.ChatDeployment,
        $"azure:{azure.EmbeddingDeployment}", DocumentPrefix: "", QueryPrefix: ""));
    builder.Services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(
        azureClient.GetEmbeddingClient(azure.EmbeddingDeployment).AsIEmbeddingGenerator());
    chatPipeline = builder.Services.AddChatClient(azureClient.GetChatClient(azure.ChatDeployment).AsIChatClient());
}
else
{
    // nomic-embed-text was trained with these task prefixes; using them improves search quality.
    builder.Services.AddSingleton(new AiModelInfo(AiProvider.Ollama, ollama.ChatModel,
        $"ollama:{ollama.EmbeddingModel}", DocumentPrefix: "search_document: ", QueryPrefix: "search_query: "));
    builder.Services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(_ => new OllamaApiClient(
        new HttpClient { BaseAddress = new Uri(ollama.Endpoint), Timeout = TimeSpan.FromSeconds(ollama.TimeoutSeconds) },
        ollama.EmbeddingModel));
    chatPipeline = builder.Services.AddChatClient(sp => sp.GetRequiredService<OllamaApiClient>());
}

// Each Use* call wraps the client in middleware, like ASP.NET Core middleware around a request.
chatPipeline
    .UseFunctionInvocation()   // runs the C# tools the model asks for (TicketTools, PolicyTools)
    .UseLogging();             // logs every model call; set "Microsoft.Extensions.AI" to Trace to see full prompts

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<LlmUpstreamExceptionHandler>();

var app = builder.Build();

app.UseExceptionHandler();

app.UseDefaultFiles();   // "/" serves wwwroot/index.html (the chat page)
app.UseStaticFiles();

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();    // after authentication, so limits are per signed-in user

app.MapHealthEndpoints();
app.MapChatEndpoints();
app.MapExtractionEndpoints();
app.MapTicketEndpoints();

var documentsRoot = Path.Combine(app.Environment.ContentRootPath, "Documents");
app.MapDocumentEndpoints(documentsRoot);

if (features.InitializeDatabase)
{
    // Creates or upgrades tables, demo data and Row-Level Security policies. Every step is idempotent.
    await DatabaseInitializer.InitializeAsync(connectionString, app.Logger);
}

if (features.IngestDocuments)
{
    // Reads Documents/**/*.pdf, chunks and embeds them. Skips files that are unchanged for the current model.
    // If the embedding model isn't available, the app still starts; only policy search is unavailable.
    try
    {
        await app.Services.GetRequiredService<DocumentIngestor>().IngestFolderAsync(documentsRoot);
    }
    catch (Exception ex) when (ex is not OperationCanceledException)
    {
        app.Logger.LogWarning(ex, "Policy documents were not ingested. With Ollama, run: ollama pull {Model}", ollama.EmbeddingModel);
    }
}

if (features.DemoLogin)
{
    app.MapDevEndpoints();
}

app.Run();

// Lets integration tests use WebApplicationFactory<Program> later.
public partial class Program;
