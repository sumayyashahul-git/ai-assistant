using AiAssistant.Api.Configuration;
using Microsoft.Extensions.Options;
using OllamaSharp;

namespace AiAssistant.Api.Health;

public static class HealthEndpoints
{
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        // Answers the two most common "why doesn't it work" questions:
        // is Ollama running, and is the configured model pulled?
        app.MapGet("/api/health/ollama", async (
            OllamaApiClient ollama,
            IOptions<OllamaSettings> options,
            CancellationToken cancellationToken) =>
        {
            var settings = options.Value;
            try
            {
                var models = await ollama.ListLocalModelsAsync(cancellationToken);
                var names = models.Select(m => m.Name).ToArray();
                var modelPulled = names.Any(n => n.StartsWith(settings.ChatModel, StringComparison.OrdinalIgnoreCase));

                return Results.Ok(new
                {
                    status = modelPulled ? "ready" : "model-missing",
                    endpoint = settings.Endpoint,
                    configuredModel = settings.ChatModel,
                    modelPulled,
                    hint = modelPulled ? null : $"Run: ollama pull {settings.ChatModel}",
                    localModels = names
                });
            }
            catch (HttpRequestException ex)
            {
                return Results.Problem(
                    title: "Ollama is not reachable.",
                    detail: $"{ex.Message} Is 'ollama serve' running at {settings.Endpoint}?",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        }).WithTags("Health");

        return app;
    }
}
