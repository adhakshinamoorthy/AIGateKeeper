# AI GateKeeper

AI GateKeeper is an anonymous AI chat application with a transparent, application-wide request gate in front of GitHub Models. Visitors can chat without signing in while a shared quota protects the upstream token from burst traffic.

The MVP uses one ASP.NET Core application serving the React client and API, one PostgreSQL database for request metadata, and one in-memory fixed-window limiter.

## Features

- Anonymous chat with no accounts or authentication flow.
- Streaming assistant responses over Server-Sent Events (SSE).
- Global fixed-window limit of 15 chat requests per 60 seconds, shared by all visitors.
- Live usage meter, percentage used, and reset countdown.
- Expandable masked per-IP usage breakdown for the current window.
- Server-side GitHub Models authentication; the token never reaches the browser.
- PostgreSQL audit metadata for allowed and rejected requests.
- Configurable audit retention, 30 days by default.
- `/health/live` liveness endpoint for deployment checks.

Conversation messages stay in browser memory and are lost after refresh. Chat content is never stored in PostgreSQL.

## Architecture

```text
Browser (React/Vite)
        |
        v
ASP.NET Core .NET 10 application
  |-- POST /api/chat -> global limiter -> GitHub Models SSE stream
  |-- GET /api/usage -> live counter + PostgreSQL IP aggregate
  `-- GET /health/live

PostgreSQL: request metadata only
GitHub Models: upstream LLM inference
```

The limiter is process-local, so the MVP is designed for exactly one application replica. Horizontal scaling requires a distributed limiter or an atomic database-backed counter.

## Technology stack

| Area | Technology |
|---|---|
| Backend | C# 14, ASP.NET Core Minimal API, .NET 10 |
| Frontend | React, TypeScript, Vite |
| AI provider | GitHub Models API |
| Persistence | PostgreSQL via Npgsql |
| Deployment | Docker / Docker Compose |
| Testing | .NET tests and Vitest tooling |

## Repository layout

```text
backend/AIGateKeeper.Api/       .NET API, limiter, audit queue, LLM client
backend/AIGateKeeper.Api.Tests/ backend tests
frontend/                       React/Vite client
docs/                           FRD, architecture, ADR, HLD, LLD, prototype
Dockerfile                      multi-stage production image
docker-compose.yml              app + PostgreSQL services
```

## Prerequisites

Local development requires .NET SDK 10, Node.js 24+, PostgreSQL 16+, and a GitHub Models token. Docker users need Docker Desktop with Compose support.

## Run locally

Store secrets with .NET User Secrets. Replace placeholders locally and never commit a real token.

```powershell
dotnet user-secrets set --project backend/AIGateKeeper.Api "GitHubModels:Token" "<github-models-token>"
dotnet user-secrets set --project backend/AIGateKeeper.Api "ConnectionStrings:Postgres" "Host=localhost;Database=aigatekeeper;Username=postgres;Password=<password>"
npm install --prefix frontend
npm run build --prefix frontend
dotnet run --project backend/AIGateKeeper.Api --urls http://localhost:5080
```

Open [http://localhost:5080](http://localhost:5080). The API creates the `request_log` table and indexes at startup. If PostgreSQL is unavailable, chat remains available, but audit breakdowns cannot be persisted or displayed.

For frontend iteration, keep the API on port 5080 and run `npm run dev --prefix frontend`. Vite proxies `/api` and `/health` to the API.

## Docker Compose

```powershell
Copy-Item .env.example .env
# Edit .env: set GITHUB_MODELS_TOKEN and POSTGRES_PASSWORD
docker compose up --build -d
```

Open [http://localhost:8080](http://localhost:8080). Stop the stack with `docker compose down`. PostgreSQL data is stored in the `postgres_data` named volume. Back it up before removing that volume.

In production, terminate TLS at a trusted reverse proxy, forward `X-Forwarded-For` and `X-Forwarded-Proto`, and run one application replica.

## Configuration

Environment variables use .NET's `__` nesting syntax.

| Key | Default | Purpose |
|---|---:|---|
| `GitHubModels__Endpoint` | `https://models.github.ai/inference` | GitHub Models endpoint |
| `GitHubModels__Model` | `openai/gpt-4o-mini` | Model identifier |
| `GitHubModels__Token` | required | Server-side GitHub token |
| `GitHubModels__TimeoutSeconds` | `60` | Upstream timeout |
| `RateLimit__PermitLimit` | `15` | Global permits per window |
| `RateLimit__WindowSeconds` | `60` | Fixed-window duration |
| `Audit__RetentionDays` | `30` | Metadata retention |
| `Audit__QueueCapacity` | `1000` | Async audit queue size |
| `ConnectionStrings__Postgres` | required | PostgreSQL connection string |

## API endpoints

### `POST /api/chat`

```json
{"message":"Explain rate limiting simply","conversationId":"<client-generated-id>"}
```

Returns an SSE stream containing `token`, `done`, or `error` events. Empty messages and messages over 4,000 characters return `400`. Requests over quota return `429` with `Retry-After` and reset information.

### `GET /api/usage`

Returns the current count, limit, percentage, reset timestamp, and masked per-IP totals. This endpoint is not rate-limited.

### `GET /health/live`

Returns `{ "status": "healthy" }` with HTTP 200 when the application is running.

## Verification

```powershell
dotnet test AIGateKeeper.slnx -c Release
npm run lint --prefix frontend
npm run build --prefix frontend
dotnet publish backend/AIGateKeeper.Api/AIGateKeeper.Api.csproj -c Release
```

## Security and privacy

- Keep the GitHub Models token in User Secrets, environment variables, or a production secret manager.
- Never place the token in frontend code or committed configuration.
- Audited fields are IP address, timestamp, outcome, and window start; chat content is excluded.
- IP addresses are masked before the usage API returns them.
- Audit writes are asynchronous and non-critical to chat availability.
- Use HTTPS outside local development.

## Known limitations and next steps

- The in-memory limiter resets when the process restarts.
- Horizontal scaling needs a distributed rate-limit store.
- Conversations are not persisted across refreshes.
- Admin dashboards, per-user quotas, billing, and content moderation are out of scope for this phase.

See [`docs/01-FRD.md`](docs/01-FRD.md), [`docs/02-Architecture.md`](docs/02-Architecture.md), [`docs/03-ADR.md`](docs/03-ADR.md), [`docs/04-HLD.md`](docs/04-HLD.md), and [`docs/05-LLD.md`](docs/05-LLD.md) for detailed specifications.

## License

This project is licensed under the [MIT License](LICENSE.txt).
