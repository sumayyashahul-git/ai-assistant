namespace AiAssistant.Api.Configuration;

public enum AiProvider
{
    Ollama,
    AzureOpenAI
}

/// <summary>Which model provider the app uses. Everything else only sees IChatClient and IEmbeddingGenerator.</summary>
public sealed class AiSettings
{
    public const string SectionName = "AI";

    public AiProvider Provider { get; set; } = AiProvider.Ollama;
}

/// <summary>
/// Azure OpenAI (Microsoft Foundry) settings. Deployment names are the names you give the models
/// when you deploy them in the Azure portal, not the model names themselves.
/// Leave ApiKey empty in Azure to use the App Service's managed identity instead of a key.
/// </summary>
public sealed class AzureOpenAISettings
{
    public const string SectionName = "AzureOpenAI";

    public string Endpoint { get; set; } = "";
    public string? ApiKey { get; set; }
    public string ChatDeployment { get; set; } = "chat";
    public string EmbeddingDeployment { get; set; } = "embeddings";
}

/// <summary>
/// What is actually in use, resolved at startup. EmbeddingModel is stored with each document so a
/// provider switch re-embeds documents (vectors from different models can't be compared).
/// Prefixes are specific to nomic-embed-text, which was trained with them; other models use none.
/// </summary>
public sealed record AiModelInfo(
    AiProvider Provider,
    string ChatModel,
    string EmbeddingModel,
    string DocumentPrefix,
    string QueryPrefix);

public sealed class RateLimitSettings
{
    public const string SectionName = "RateLimiting";

    /// <summary>AI requests (chat + ticket drafts) each user may make per minute.</summary>
    public int AiRequestsPerMinute { get; set; } = 20;
}

public sealed class FeatureSettings
{
    public const string SectionName = "Features";

    /// <summary>Create/upgrade the database schema and demo data at startup.</summary>
    public bool InitializeDatabase { get; set; } = true;

    /// <summary>Read the PDFs in Documents/ at startup and embed new or changed ones.</summary>
    public bool IngestDocuments { get; set; } = true;

    /// <summary>
    /// Show the "Switch demo user" login. Fine for a public portfolio demo with fictional data;
    /// a real deployment would turn this off and use Entra ID.
    /// </summary>
    public bool DemoLogin { get; set; } = true;
}
