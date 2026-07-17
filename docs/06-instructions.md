# instructions.md
## Setup & Run Guide — AI Interactive Chatbot Web Application

This guide covers prerequisites, configuration, and running the app locally. It assumes the application has been implemented per the LLD — this document does not contain implementation code, only setup steps.

---

## 1. Prerequisites

| Tool | Version | Notes |
|---|---|---|
| .NET SDK | 10.x | Backend runtime |
| Node.js | 20.x LTS or later | React frontend tooling |
| PostgreSQL | 16.x or later | Local instance or Docker container |
| GitHub Personal Access Token (PAT) | — | Needs access to GitHub Models inference. Generate at github.com → Settings → Developer settings → Personal access tokens. |

---

## 2. GitHub Models Access

1. Confirm your GitHub account has access to GitHub Models (currently available to GitHub users; check current eligibility at https://github.com/marketplace/models since this can change).
2. Generate a PAT with the scope required for model inference access.
3. **Do not commit this token anywhere.** It will be supplied as an environment variable / user secret (Section 4).
4. Note the exact model identifier you intend to use (e.g., `openai/gpt-4o-mini`) and check its current published rate-limit tier on the model's page — this informs whether the app's 15 RPM ceiling is still appropriately conservative relative to GitHub's own limit for that specific model.

---

## 3. Database Setup

1. Create a database:
   ```
   createdb chatbot_db
   ```
2. Apply the schema from LLD Section 2.1 (`request_log` table + indexes). If using EF Core migrations in the actual implementation, this would be `dotnet ef database update`; if applying raw SQL, run the DDL directly against `chatbot_db`.
3. Verify connectivity:
   ```
   psql -d chatbot_db -c "\dt"
   ```
   You should see `request_log` listed.

---

## 4. Configuration / Secrets

Do **not** put secrets in `appsettings.json`. Use one of:

**Local development — .NET User Secrets:**
```
dotnet user-secrets init
dotnet user-secrets set "GitHubModels:Token" "<your-PAT>"
dotnet user-secrets set "ConnectionStrings:Postgres" "Host=localhost;Database=chatbot_db;Username=postgres;Password=<your-password>"
```

**Environment variables (works for local or server deployment):**
```
export GitHubModels__Token="<your-PAT>"
export ConnectionStrings__Postgres="Host=localhost;Database=chatbot_db;Username=postgres;Password=<your-password>"
```

Non-secret configuration (model name, rate limit values) lives in `appsettings.json` per LLD Section 5 and can be overridden per environment via `appsettings.Production.json` if needed.

---

## 5. Running the Backend

```
cd backend
dotnet restore
dotnet run
```
- Default port: `https://localhost:5001` (adjust per your `launchSettings.json`).
- On startup, verify the console shows a successful PostgreSQL connection and no missing-configuration errors for `GitHubModels:Token`.

---

## 6. Running the Frontend

```
cd frontend
npm install
npm run dev
```
- Configure the frontend's API base URL (e.g., in a `.env` file: `VITE_API_BASE_URL=https://localhost:5001`) to point at the backend from Section 5.

---

## 7. Verifying the Rate Limiter Locally

1. Start both backend and frontend.
2. Send 15 chat messages in quick succession (script or manual) — all should succeed.
3. Send a 16th within the same 60-second window — expect HTTP 429 with a `Retry-After` header and the usage widget showing "limit reached."
4. Wait for the countdown to reach zero and confirm the 17th request (first of the new window) succeeds.
5. Check `GET /api/usage` at each step to confirm `count`, `percent`, and `resetAt` update correctly.
6. Query `request_log` directly to confirm both allowed and rejected requests were persisted:
   ```
   psql -d chatbot_db -c "SELECT ip_address, outcome, requested_at FROM request_log ORDER BY requested_at DESC LIMIT 20;"
   ```

---

## 8. Deployment Notes (Single Instance)

- Deploy the backend as a single process/container — **do not** scale to multiple instances without first revisiting ADR-004 (the in-memory rate limiter does not coordinate across instances).
- Ensure the PostgreSQL connection string points to a durable, backed-up instance (not the same throwaway container used for local dev).
- Serve the React build as static files (e.g., `npm run build`) either from the same backend process or a separate static host/CDN in front of the API.
- Confirm HTTPS is enforced end-to-end in production.

---

## 9. Troubleshooting

| Symptom | Likely Cause |
|---|---|
| 401/403 from GitHub Models | PAT missing, expired, or lacks model access scope |
| Usage widget stuck at 0/15 after requests succeed | Check `AuditLogger` write path / PostgreSQL connectivity — the widget's breakdown depends on `request_log`, though live count depends on the in-memory limiter, so distinguish which part is failing |
| Limit resets don't match expectation | Confirm server clock/timezone; `window_start` and `resetAt` calculations assume UTC |
| All requests rejected immediately after deploy | Confirm `RateLimit:PermitLimit` config wasn't accidentally set to 0, and that the app didn't inherit stale state from a prior process |

---

*End of instructions.md*
