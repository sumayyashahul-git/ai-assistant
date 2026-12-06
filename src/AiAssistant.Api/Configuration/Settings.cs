using System.ComponentModel.DataAnnotations;

namespace AiAssistant.Api.Configuration;

/// <summary>Where the model server lives and which model to use.</summary>
public sealed class OllamaSettings
{
    public const string SectionName = "Ollama";

    [Required, Url]
    public string Endpoint { get; set; } = "http://localhost:11434";

    /// <summary>Must be a model you have pulled, e.g. <c>ollama pull llama3.2</c>.</summary>
    [Required]
    public string ChatModel { get; set; } = "llama3.2";

    /// <summary>Turns text into vectors for document search: <c>ollama pull nomic-embed-text</c>.</summary>
    [Required]
    public string EmbeddingModel { get; set; } = "nomic-embed-text";

    /// <summary>Local models can be slow on first load (weights are read into memory), so this is longer than the HttpClient default of 100s.</summary>
    [Range(10, 1800)]
    public int TimeoutSeconds { get; set; } = 300;
}

/// <summary>How the assistant behaves, independent of which model provider is used.</summary>
public sealed class AssistantSettings
{
    public const string SectionName = "Assistant";

    [Required]
    public string SystemPrompt { get; set; } = "You are a helpful assistant.";

    /// <summary>
    /// How many past messages (user + assistant) are resent to the model on each turn.
    /// The model is stateless: history has to be sent every time, and it costs context-window space and latency.
    /// </summary>
    [Range(2, 200)]
    public int MaxHistoryMessages { get; set; } = 20;

    /// <summary>0 = deterministic and focused, higher = more varied.</summary>
    [Range(0.0, 2.0)]
    public float Temperature { get; set; } = 0.3f;

    [Range(64, 8192)]
    public int MaxOutputTokens { get; set; } = 1024;
}
