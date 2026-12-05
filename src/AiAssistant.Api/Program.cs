using AiAssistant.Api.Chat;
using AiAssistant.Api.Configuration;
using AiAssistant.Api.Extraction;
using AiAssistant.Api.Health;
using AiAssistant.Api.Infrastructure;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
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
// The rest of the app depends only on IChatClient. Swapping Ollama for Azure OpenAI later
// means changing this one registration, not the endpoints.
// Each Use* call wraps the client in middleware, like ASP.NET Core middleware around a request.
builder.Services.AddChatClient(sp => sp.GetRequiredService<OllamaApiClient>())
    .UseFunctionInvocation()   // runs C# tools the model asks for (used in phase 2)
    .UseLogging();             // logs every model call; set "Microsoft.Extensions.AI" to Trace to see full prompts

builder.Services.AddSingleton<ConversationStore>();

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<LlmUpstreamExceptionHandler>();

var app = builder.Build();

app.UseExceptionHandler();
app.UseExceptionHandler();

app.UseDefaultFiles();   // "/" serves wwwroot/index.html (the chat page)
app.UseStaticFiles();

app.MapHealthEndpoints();
app.MapChatEndpoints();
app.MapExtractionEndpoints();

app.Run();

// Lets integration tests use WebApplicationFactory<Program> later.
public partial class Program;
