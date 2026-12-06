using AiAssistant.Api.Configuration;
using Microsoft.Extensions.Options;
using OllamaSharp;

namespace AiAssistant.Api.Health;

public static class HealthEndpoints
{
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        // Answers the two most common "why doesn't it work" questions:
        // is Ollama running, and are the chat and embedding models pulled?
        app.MapGet("/api/health/ollama", async (
            OllamaApiClient ollama,
            IOptions<OllamaSettings> options,
            AiModelInfo activeModels,
            CancellationToken cancellationToken) =>
        {
            var settings = options.Value;

            // In the cloud there is no Ollama to check; report the configured provider instead.
            if (activeModels.Provider != AiProvider.Ollama)
            {
                return Results.Ok(new
                {
                    status = "ready",
                    provider = activeModels.Provider.ToString(),
                    configuredModel = activeModels.ChatModel,
                    embeddingModel = activeModels.EmbeddingModel
                });
            }

            try
            {
                var models = await ollama.ListLocalModelsAsync(cancellationToken);
                var names = models.Select(m => m.Name).ToArray();
                var modelPulled = names.Any(n => n.StartsWith(settings.ChatModel, StringComparison.OrdinalIgnoreCase));
                var embeddingModelPulled = names.Any(n => n.StartsWith(settings.EmbeddingModel, StringComparison.OrdinalIgnoreCase));

                var missing = new[] { (modelPulled, settings.ChatModel), (embeddingModelPulled, settings.EmbeddingModel) }
                    .Where(m => !m.Item1)
                    .Select(m => m.Item2)
                    .ToArray();

                return Results.Ok(new
                {
                    status = missing.Length == 0 ? "ready" : "model-missing",
                    provider = activeModels.Provider.ToString(),
                    endpoint = settings.Endpoint,
                    configuredModel = settings.ChatModel,
                    modelPulled,
                    embeddingModel = settings.EmbeddingModel,
                    embeddingModelPulled,
                    hint = missing.Length == 0 ? null : "Run: " + string.Join(" and ", missing.Select(m => $"ollama pull {m}")),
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
