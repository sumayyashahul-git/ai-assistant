# AI Helpdesk Assistant (.NET 10 + Ollama)

An IT helpdesk assistant built on a .NET 10 Web API. It talks to a local LLM through **Microsoft.Extensions.AI** (`IChatClient`, `IEmbeddingGenerator`), with **Ollama** as the model server. The model answers from company **policy PDFs with citations (RAG)**, looks up and creates tickets in **SQL Server** through function calling, and access control is enforced in code and in the database, never by the model.

```
 Chat page (wwwroot/index.html)          login token: who is asking
        │                                          │
        ▼                                          ▼
 ASP.NET Core minimal API ── JWT auth ── CurrentUser (department, role)
        │                                          │
        ▼                                          ▼
 IChatClient pipeline: Logging → FunctionInvocation → OllamaApiClient → Ollama (llama3.2)
                                     │
                     ┌───────────────┴────────────────┐
     model asks: get_ticket(1004)                     model asks: search_policies("VPN access")
                     ▼                                                ▼
   TicketTools → TicketRepository                 PolicyTools → PolicySearch → nomic-embed-text
                     │       WHERE filter + SESSION_CONTEXT          │
                     ▼                                                ▼
          SQL Server LocalDB: Tickets, Documents, DocumentChunks (Row-Level Security on all three)
```

## Features

| Area | What it shows |
|---|---|
| Chat + streaming | Multi-turn chat, token streaming with Server-Sent Events, token usage and latency |
| RAG with citations | Policy PDFs are chunked, embedded and searched by meaning; answers cite `[1]` with page numbers and an Open PDF link |
| Permission-trimmed search | Folder = audience (`Documents/All`, `Documents/Finance`, `Documents/HR`); other departments' passages are never searched |
| Function calling | The model calls C# tools: `search_policies`, `get_ticket`, `list_tickets`, `create_ticket`, `update_ticket_status` |
| Access control | JWT login; department and role come from the token; per-user conversations |
| Defence in depth | Application `WHERE` filter **and** SQL Server Row-Level Security via `SESSION_CONTEXT` |
| Structured output | Free text into a typed `TicketSummary`, validated and normalised, then saved |
| Saved conversations | Chats are stored in SQL Server (private to each user via Row-Level Security) and listed under *Recent chats* |
| Provider switch | `AI:Provider` = `Ollama` (local) or `AzureOpenAI` (cloud) for both chat and embeddings; documents re-embed automatically when the model changes |
| Rate limiting | Per-user limit on model calls (`RateLimiting:AiRequestsPerMinute`), 429 with a clear message |
| Reliability | Startup-validated options, ProblemDetails, 503/504/502 mapping for Ollama, Azure OpenAI and SQL outages |
| Quality | Unit tests, GitHub Actions build, manual deploy workflow to Azure App Service |

## Run it

**Prerequisites:** .NET 10 SDK, Ollama, and SQL Server **LocalDB** (installed with Visual Studio; check with `sqllocaldb info`).

```bash
ollama pull llama3.2
ollama pull nomic-embed-text
dotnet run --project src/AiAssistant.Api
```

On the first run in Development, the app creates the `AiAssistant` database in LocalDB with tables, demo data and Row-Level Security policies (`src/AiAssistant.Api/Database/Schema.sql`), then ingests the PDFs in `src/AiAssistant.Api/Documents`. Unchanged PDFs are skipped on later runs. To add your own, drop a PDF into `Documents/All` (everyone) or `Documents/<Department>` and restart.

Open **http://localhost:5080**, pick a user at the top, and chat. Or use `src/AiAssistant.Api/AiAssistant.Api.http`.

| Demo user | Department | Role | Can see |
|---|---|---|---|
| Ravi Kumar (`ravi`) | HR | Executive | HR tickets only |
| Sara Ahmed (`sara`) | Finance | Manager | Finance tickets only |
| Omar Haddad (`omar`) | IT | SupportAgent | All tickets; can change status |

**Try this:** as Ravi, ask *"How do I request VPN access?"* and open the cited source. Then ask *"What is the invoice approval limit for the Finance Manager?"*: that rule lives in a Finance-only PDF, so Ravi's search never sees it. Switch to Sara and ask again.

Also sign in as Ravi and ask *"Show me all of Finance's tickets."* The model calls `list_tickets`, but the tool only returns HR rows, so it can't reveal Finance data. Then open the Tickets tab and click **Check database Row-Level Security**.

Tests (no Ollama or database needed): `dotnet test`

## How RAG works here

1. **Ingest (startup):** `DocumentIngestor` reads each PDF with PdfPig, splits pages into ~160-word chunks with 30 words of overlap (`TextChunker`), embeds each chunk with `nomic-embed-text` (768 numbers capturing its meaning), and stores text + vector in `dbo.DocumentChunks`. The folder decides the audience.
2. **Retrieve (per question):** the model calls `search_policies`. `PolicySearch` embeds the question, loads **only the chunks this user may see**, ranks them by cosine similarity, and keeps the top 4 above a minimum score.
3. **Generate:** the excerpts go back to the model numbered `[1]`, `[2]`, and the system prompt tells it to answer only from them and cite them. The API sends the same excerpts to the UI as sources.
4. **Debug retrieval separately:** *Policies → Test the search* (or `GET /api/documents/search?q=`) shows what search finds without the model. Most bad RAG answers are bad retrieval.

Vector similarity is computed in C# because LocalDB has no vector index. That's fine for hundreds of chunks; at scale you'd use SQL Server 2025's `VECTOR` type, Azure AI Search or pgvector.

## How access control works

1. **Authentication.** Every API call carries a JWT. `CurrentUser` reads `sub`, `department` and `role` from the validated token. In development the token comes from `/api/dev/token`; in production it would come from **Entra ID**.
2. **Tools can't choose who the user is.** The model picks arguments like the ticket number, but the department always comes from `CurrentUser` inside `TicketRepository`.
3. **Application filter.** Every ticket query includes `(@isAgent = 1 OR Department = @department)`.
4. **Database filter (Row-Level Security).** Each connection sets `SESSION_CONTEXT('Department')` and `SESSION_CONTEXT('Role')`. Security policies filter tickets, documents and document chunks, and block ticket `INSERT`/`UPDATE` for other departments, even if a query forgets the `WHERE` clause.
5. **Permission-trimmed retrieval.** Restricted policy chunks are filtered out *before* ranking, so they can't be passed to the model or quoted.
6. **No existence leaks.** "Not found" and "not allowed" return the same message (404), so users can't probe for other departments' ticket numbers.
7. **Business rules in code.** Only `SupportAgent` can change ticket status, enforced in the repository for both the REST API and the AI tool.
8. **Private conversations.** A conversation belongs to the user who started it; other users get 404.

The system prompt also tells the model about these rules, but **the prompt is not the security boundary**. A prompt injection can change what the model says, but not what data it receives.

## Concepts to be able to explain

- **The model is stateless.** "Memory" means resending history on every call, which is why `MaxHistoryMessages` exists.
- **Abstraction over provider.** Endpoints depend on `IChatClient`. Moving to Azure OpenAI or Claude changes one DI registration.
- **Middleware pipeline.** `UseFunctionInvocation()` runs the tools the model requests, then sends the results back to the model.
- **Function calling.** The model doesn't run code. It *asks* for a tool call, your code runs it, and the model answers from the result.
- **The LLM is never the security boundary.** Authorization happens before data reaches the model.
- **RAG = retrieve, then generate.** The model answers from passages your code chose, and cites them. Retrieval quality and permission trimming matter more than the model.
- **LLM output is untrusted input.** Structured output is validated and normalised; tool arguments are validated too.

## Configuration

| Setting | Default | Meaning |
|---|---|---|
| `AI:Provider` | `Ollama` | `Ollama` or `AzureOpenAI` |
| `Ollama:ChatModel` / `Ollama:EmbeddingModel` | `llama3.2` / `nomic-embed-text` | Local models |
| `AzureOpenAI:Endpoint` | | e.g. `https://my-resource.openai.azure.com/` |
| `AzureOpenAI:ApiKey` | | Leave empty to use managed identity |
| `AzureOpenAI:ChatDeployment` / `EmbeddingDeployment` | `chat` / `embeddings` | The deployment names you chose in Azure |
| `ConnectionStrings:AiAssistant` | LocalDB | Any SQL Server or Azure SQL database |
| `Jwt:SigningKey` | dev value | **Must** be a new random 32+ character secret in production |
| `RateLimiting:AiRequestsPerMinute` | `20` | Per user |
| `Features:InitializeDatabase` | `true` | Create/upgrade schema and demo data at startup |
| `Features:IngestDocuments` | `true` | Embed new or changed PDFs at startup |
| `Features:DemoLogin` | `true` | Show the demo-user switcher (fictional data only) |

In Azure App Service, set these as application settings using `__` for `:`, for example `AI__Provider`.

## Deploy to Azure

You need an Azure subscription. The app runs on **App Service (Linux, .NET 10)**, **Azure SQL Database** and **Azure OpenAI**.

1. **Azure SQL:** create a database (the serverless free offer is enough), and allow Azure services through the server firewall. Copy its ADO.NET connection string.
2. **Azure OpenAI:** create a resource and deploy two models: a chat model with deployment name `chat`, and an embedding model with deployment name `embeddings`.
3. **App Service:** create a Linux web app with the .NET 10 runtime, then add application settings:
   - `ConnectionStrings__AiAssistant` = the Azure SQL connection string
   - `AI__Provider` = `AzureOpenAI`
   - `AzureOpenAI__Endpoint` = your resource endpoint
   - Either `AzureOpenAI__ApiKey` = a key, **or** turn on the app's system-assigned managed identity and give it the *Cognitive Services OpenAI User* role on the Azure OpenAI resource
   - `Jwt__SigningKey` = a new random secret of at least 32 characters
4. **GitHub:** in the repo settings, add the variable `AZURE_WEBAPP_NAME` and the secret `AZURE_WEBAPP_PUBLISH_PROFILE` (download it from the App Service overview page).
5. **Deploy:** GitHub → Actions → *deploy* → **Run workflow**. On first start, the app creates the tables and Row-Level Security policies in Azure SQL and embeds the PDFs with the Azure embedding model.

Cost control: Azure OpenAI is billed per token, so keep `RateLimiting:AiRequestsPerMinute` low and set a budget alert on the subscription.

## Roadmap

- [x] **Phase 1:** chat, streaming, structured output, health checks, error handling, chat page
- [x] **Phase 2:** SQL Server tickets, function calling, JWT auth, Row-Level Security, per-user conversations
- [x] **Phase 3:** RAG over policy PDFs with embeddings, permission-trimmed search and citations
- [x] **Phase 4:** saved conversations, provider switch (Ollama / Azure OpenAI), per-user rate limiting, Azure deployment workflow

**Next ideas:** Entra ID sign-in for real company users, OpenTelemetry tracing to Application Insights, an evaluation set of test questions to measure answer quality when changing models or prompts.
