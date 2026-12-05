# AI Helpdesk Assistant (.NET 10 + Ollama)

An IT helpdesk assistant built on a .NET 10 Web API. It talks to a local LLM through **Microsoft.Extensions.AI** (`IChatClient`), with **Ollama** as the model server. The model can look up and create tickets in **SQL Server** through function calling, and access control is enforced in code and in the database, never by the model.

```
 Chat page (wwwroot/index.html)          login token: who is asking
        │                                          │
        ▼                                          ▼
 ASP.NET Core minimal API ── JWT auth ── CurrentUser (department, role)
        │                                          │
        ▼                                          ▼
 IChatClient pipeline: Logging → FunctionInvocation → OllamaApiClient → Ollama (llama3.2)
                                     │
                                     ▼  model asks: get_ticket(1004)
                               TicketTools → TicketRepository (Dapper)
                                                   │  WHERE filter + SESSION_CONTEXT
                                                   ▼
                                   SQL Server LocalDB (Row-Level Security)
```

## Features

| Area | What it shows |
|---|---|
| Chat + streaming | Multi-turn chat, token streaming with Server-Sent Events, token usage and latency |
| Function calling | The model calls C# tools: `get_ticket`, `list_tickets`, `create_ticket`, `update_ticket_status` |
| Access control | JWT login; department and role come from the token; per-user conversations |
| Defence in depth | Application `WHERE` filter **and** SQL Server Row-Level Security via `SESSION_CONTEXT` |
| Structured output | Free text into a typed `TicketSummary`, validated and normalised, then saved |
| Reliability | Startup-validated options, ProblemDetails, 503/504 mapping for Ollama and SQL outages |
| Quality | Unit tests, GitHub Actions build |

## Run it

**Prerequisites:** .NET 10 SDK, Ollama, and SQL Server **LocalDB** (installed with Visual Studio; check with `sqllocaldb info`).

```bash
ollama pull llama3.2
dotnet run --project src/AiAssistant.Api
```

On the first run in Development, the app creates the `AiAssistant` database in LocalDB, with tables, demo data and the Row-Level Security policy (`src/AiAssistant.Api/Database/Schema.sql`).

Open **http://localhost:5080**, pick a user at the top, and chat. Or use `src/AiAssistant.Api/AiAssistant.Api.http`.

| Demo user | Department | Role | Can see |
|---|---|---|---|
| Ravi Kumar (`ravi`) | HR | Executive | HR tickets only |
| Sara Ahmed (`sara`) | Finance | Manager | Finance tickets only |
| Omar Haddad (`omar`) | IT | SupportAgent | All tickets; can change status |

**Try this:** sign in as Ravi and ask *"Show me all of Finance's tickets."* The model calls `list_tickets`, but the tool only returns HR rows, so it can't reveal Finance data. Then open the Tickets tab and click **Check database Row-Level Security**.

Tests (no Ollama or database needed): `dotnet test`

## How access control works

1. **Authentication.** Every API call carries a JWT. `CurrentUser` reads `sub`, `department` and `role` from the validated token. In development the token comes from `/api/dev/token`; in production it would come from **Entra ID**.
2. **Tools can't choose who the user is.** The model picks arguments like the ticket number, but the department always comes from `CurrentUser` inside `TicketRepository`.
3. **Application filter.** Every ticket query includes `(@isAgent = 1 OR Department = @department)`.
4. **Database filter (Row-Level Security).** Each connection sets `SESSION_CONTEXT('Department')` and `SESSION_CONTEXT('Role')`. A security policy filters `SELECT` and blocks `INSERT`/`UPDATE` for other departments, even if a query forgets the `WHERE` clause.
5. **No existence leaks.** "Not found" and "not allowed" return the same message (404), so users can't probe for other departments' ticket numbers.
6. **Business rules in code.** Only `SupportAgent` can change ticket status, enforced in the repository for both the REST API and the AI tool.
7. **Private conversations.** A conversation belongs to the user who started it; other users get 404.

The system prompt also tells the model about these rules, but **the prompt is not the security boundary**. A prompt injection can change what the model says, but not what data it receives.

## Concepts to be able to explain

- **The model is stateless.** "Memory" means resending history on every call, which is why `MaxHistoryMessages` exists.
- **Abstraction over provider.** Endpoints depend on `IChatClient`. Moving to Azure OpenAI or Claude changes one DI registration.
- **Middleware pipeline.** `UseFunctionInvocation()` runs the tools the model requests, then sends the results back to the model.
- **Function calling.** The model doesn't run code. It *asks* for a tool call, your code runs it, and the model answers from the result.
- **The LLM is never the security boundary.** Authorization happens before data reaches the model.
- **LLM output is untrusted input.** Structured output is validated and normalised; tool arguments are validated too.

## Roadmap

- [x] **Phase 1:** chat, streaming, structured output, health checks, error handling, chat page
- [x] **Phase 2:** SQL Server tickets, function calling, JWT auth, Row-Level Security, per-user conversations
- [ ] **Phase 3: RAG over PDFs.** Policy documents chunked, embedded with `nomic-embed-text`, searched with **permission trimming**, and answered with citations.
- [ ] **Phase 4: production.** Entra ID login, conversations persisted in SQL Server, OpenTelemetry, rate limiting, provider switch to Azure OpenAI or Claude, deployment to Azure App Service.
