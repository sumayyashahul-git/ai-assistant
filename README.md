# AI Assistant (.NET 10 + Ollama)

A .NET 10 Web API that talks to a local LLM through **Microsoft.Extensions.AI** (`IChatClient`), with **Ollama** as the model server. It's built in phases, from plain chat to tool calling to RAG over PDFs.

```
 Client (.http / curl / UI)
        │
        ▼
 ASP.NET Core minimal API  ──  ConversationStore (history window)
        │
        ▼
 IChatClient pipeline:  Logging → FunctionInvocation → OllamaApiClient
        │                                                    │
        │  (swap this one registration for Azure OpenAI)     ▼
        └──────────────────────────────────────────▶  Ollama :11434 (llama3.2)
```

## Phase 1: what's built

| Endpoint | What it shows |
|---|---|
| `GET /api/health/ollama` | Dependency check: is Ollama up, is the model pulled |
| `POST /api/chat` | Multi-turn chat with token usage and latency |
| `POST /api/chat/stream` | Token streaming with Server-Sent Events |
| `GET /api/chat/{id}` / `DELETE` | Inspect or clear conversation history |
| `POST /api/extract/ticket` | Structured output: free text into a typed C# object |

Other features: startup-validated options, ProblemDetails errors (503 when Ollama is down, 504 on timeout), unit tests, and a GitHub Actions build.

## Run it

**Prerequisites:** .NET 10 SDK, and Ollama ([ollama.com/download](https://ollama.com/download)) or Docker.

```bash
# 1. Get a model (~2 GB). llama3.2 supports tool calling, which phase 2 needs.
ollama pull llama3.2
#    or with Docker:  docker compose up -d && docker compose exec ollama ollama pull llama3.2

# 2. Run the API
dotnet run --project src/AiAssistant.Api

# 3. Check health, then use src/AiAssistant.Api/AiAssistant.Api.http in VS / Rider / VS Code
curl http://localhost:5080/api/health/ollama

# 4. Watch tokens stream
curl -N -X POST http://localhost:5080/api/chat/stream \
  -H "Content-Type: application/json" \
  -d '{"message":"Explain async/await in C# simply"}'

# Tests (no Ollama needed)
dotnet test
```

In Development, the `Microsoft.Extensions.AI` log level is `Trace`, so the console shows every prompt sent to the model and every response. Read these logs: they show what the model actually receives, including the resent history.

To try another model, change `Ollama:ChatModel` in `appsettings.json` (for example `qwen2.5:7b` or `phi4-mini`) and compare quality and speed.

## Concepts to be able to explain

- **The model is stateless.** "Memory" means resending history on every call. That's why `MaxHistoryMessages` exists: context window, cost and latency all grow with history.
- **Abstraction over provider.** Endpoints depend on `IChatClient`, not Ollama. Moving to Azure OpenAI changes one DI registration.
- **Middleware pipeline.** `UseLogging()` and `UseFunctionInvocation()` wrap the client, the same idea as ASP.NET Core middleware.
- **History is committed only after success.** A failed or cancelled call leaves no orphan message behind.
- **Structured output plus validation.** The model is asked to follow a JSON schema, but its output is still checked and normalised, because LLM output is untrusted input.
- **Treat the LLM as an upstream dependency.** Use timeouts, health checks, and 503/504 mapping, as with any external API.

## Roadmap

- [x] **Phase 1:** chat, streaming, structured output, health and errors
- [ ] **Phase 2: function calling.** Give the model C# tools (for example, query a SQL table or call an internal API) with `AIFunctionFactory`.
- [ ] **Phase 3: RAG over PDFs.** Extract text, chunk it, create embeddings (`nomic-embed-text` through `IEmbeddingGenerator`), store vectors, retrieve them and answer with citations.
- [ ] **Phase 4: production concerns.** Persist conversations in SQL Server, add OpenTelemetry tracing, rate limiting, prompt-injection guardrails, and a config switch to Azure OpenAI.
