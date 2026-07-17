# Low-Level Design (LLD)
## AI Interactive Chatbot Web Application

> This document specifies contracts, schemas, and structure precisely enough to implement from — it intentionally does **not** include method bodies or business-logic code, per the "no coding" instruction. Everything below is design, not implementation.

---

## 1. API Contracts

### 1.1 `POST /api/chat`

**Request**
```json
{
  "message": "string, required, 1-4000 chars",
  "conversationId": "string (client-generated UUID), optional — groups messages in a single browser session only"
}
```

**Response — success (streamed, `Content-Type: text/event-stream`)**

Each SSE event is one of:
```
event: token
data: {"text": "partial response chunk"}

event: done
data: {"finishReason": "stop"}
```

**Response — rate limited (HTTP 429, `application/json`)**
```json
{
  "error": "rate_limit_exceeded",
  "message": "The shared usage limit has been reached.",
  "limit": 15,
  "windowSeconds": 60,
  "resetAt": "2026-07-17T10:15:00Z",
  "retryAfterSeconds": 23
}
```
Header: `Retry-After: 23`

**Response — upstream/AI failure (HTTP 503)**
```json
{
  "error": "ai_service_unavailable",
  "message": "The AI service is temporarily unavailable. Please try again shortly."
}
```

**Response — validation failure (HTTP 400)**
```json
{
  "error": "invalid_request",
  "message": "Message must be between 1 and 4000 characters."
}
```

---

### 1.2 `GET /api/usage`

**Request:** none (no body, no auth)

**Response — 200 OK**
```json
{
  "count": 8,
  "limit": 15,
  "percent": 53,
  "windowSeconds": 60,
  "resetAt": "2026-07-17T10:15:00Z",
  "breakdown": [
    { "ipMasked": "203.0.113.xxx", "hits": 5 },
    { "ipMasked": "198.51.100.xxx", "hits": 3 }
  ]
}
```

Notes:
- `percent` = `round(count / limit * 100)`, computed server-side.
- `breakdown` is sorted descending by `hits`.
- `ipMasked` truncates the last IPv4 octet (or last 2 groups of IPv6) — masking happens in the API layer, never send raw IPs to the client.

---

## 2. Database Schema (PostgreSQL)

### 2.1 Table: `request_log`

```sql
CREATE TABLE request_log (
    id              BIGSERIAL PRIMARY KEY,
    ip_address      INET        NOT NULL,
    requested_at    TIMESTAMPTZ NOT NULL DEFAULT now(),
    outcome         VARCHAR(10) NOT NULL CHECK (outcome IN ('allowed', 'rejected')),
    window_start    TIMESTAMPTZ NOT NULL  -- the fixed-window bucket this request belongs to
);

-- Supports "current window" aggregate + per-IP breakdown queries efficiently
CREATE INDEX idx_request_log_window_start ON request_log (window_start);
CREATE INDEX idx_request_log_window_ip ON request_log (window_start, ip_address);
```

**Design notes:**
- `window_start` is computed server-side at write time (e.g., request time truncated down to the current 60-second boundary) — this makes the "current window" query a simple equality filter rather than a time-range calculation at read time.
- No `message_text` column — content is intentionally not persisted (per ADR-008 / OD-1). If Phase 2 confirms persistent chat history, a separate `conversation` / `message` table pair should be added rather than overloading this audit table.
- `outcome = 'rejected'` rows are retained too, since they matter for the per-IP breakdown display of "who got throttled."

### 2.2 Example Queries

**Current window aggregate count (for enforcement cross-check / usage endpoint):**
```sql
SELECT COUNT(*) FILTER (WHERE outcome = 'allowed') AS allowed_count
FROM request_log
WHERE window_start = date_trunc('minute', now());
```

**Per-IP breakdown for current window:**
```sql
SELECT ip_address, COUNT(*) AS hits
FROM request_log
WHERE window_start = date_trunc('minute', now())
GROUP BY ip_address
ORDER BY hits DESC;
```

**Retention cleanup (recommended, schedule TBD — see ADR-009 follow-up):**
```sql
DELETE FROM request_log WHERE requested_at < now() - INTERVAL '30 days';
```

---

## 3. Rate Limiter Algorithm Detail

**Type:** Fixed Window, using .NET 10's built-in `System.Threading.RateLimiting.FixedWindowRateLimiter`.

**Configuration:**
```
PermitLimit   = 15
Window        = 00:01:00 (60 seconds)
QueueLimit    = 0            // reject immediately, no internal queueing (ADR-006)
AutoReplenishment = true
Partition key = constant value (e.g. "global") // ensures ONE shared bucket, not per-user
```

**Behavior:**
1. Every incoming request to `/api/chat` acquires a permit from the limiter before any other processing.
2. If a permit is available, the counter increments, the request proceeds, and `resetAt` = window start + 60s is exposed for the usage endpoint to read.
3. If no permit is available, the middleware short-circuits with HTTP 429, `Retry-After` computed as `resetAt − now`.
4. At the window boundary, the counter resets to 0 and a new window begins automatically (library-managed).

**Why Fixed Window and not Sliding Window / Token Bucket:** Fixed Window is the simplest model that satisfies "resets at a predictable time," which is exactly what the UI needs to display (a single `resetAt` timestamp). Sliding window or token bucket would give smoother throughput but a less intuitive "reset time" to show the user — not worth the complexity for a 15 RPM ceiling. (Documented here as a design rationale; formal trade-off already captured at the strategy level in ADR-001/002.)

---

## 4. Component / Interface Structure

> Interfaces and responsibilities only — no method implementations.

```
IChatService
    - Coordinates a single chat request: validation → LLM call → streaming response
    - Depends on: ILLMClient, IAuditLogger

ILLMClient
    - Wraps GitHub Models HTTP API (chat completions, streaming)
    - Reads model name + PAT from configuration
    - Translates upstream errors into normalized AiServiceException

IAuditLogger
    - Fire-and-forget: records one request outcome (ip, timestamp, outcome)
    - Must never throw in a way that blocks the calling request

IRequestLogRepository
    - GetCurrentWindowCount() -> int
    - GetCurrentWindowBreakdown() -> List<(ipMasked, hits)>
    - Insert(ipAddress, outcome, windowStart) -> void

IUsageSnapshotProvider
    - Combines live rate-limiter state (count, limit, resetAt) with
      IRequestLogRepository's breakdown to build the /api/usage response

IConversationStore   (Phase 2 placeholder — not implemented in MVP per ADR-008)
    - Reserved interface boundary so persistent history can be added later
      without changing ChatController's contract
```

---

## 5. Configuration (`appsettings.json` keys)

```json
{
  "GitHubModels": {
    "Endpoint": "https://models.github.ai/inference",
    "Model": "openai/gpt-4o-mini",
    "TimeoutSeconds": 30
  },
  "RateLimit": {
    "PermitLimit": 15,
    "WindowSeconds": 60
  },
  "ConnectionStrings": {
    "Postgres": "Host=...;Database=...;Username=...;Password=..."
  }
}
```

Secrets (`GitHubModels:Token` PAT, DB password) are **not** stored in `appsettings.json` — supplied via environment variables or a secret manager at deploy time (see `instructions.md`).

---

## 6. HTTP Status Code Reference

| Code | Meaning | Body |
|---|---|---|
| 200 | Usage snapshot returned | usage JSON |
| 200 / streamed | Chat response (SSE) | token stream |
| 400 | Invalid request payload | `invalid_request` |
| 429 | Global rate limit exceeded | `rate_limit_exceeded` + `Retry-After` header |
| 503 | Upstream AI service failure/timeout | `ai_service_unavailable` |

---

## 7. Frontend Component Structure (React)

```
<App>
 ├── <ChatWindow>
 │     ├── <MessageList>          — renders conversation (client-side state only, MVP)
 │     ├── <MessageInput>          — disabled when usage.percent >= 100
 │     └── <StreamingIndicator>
 └── <UsageWidget>
       ├── <ProgressBar percent={usage.percent} />
       ├── <ResetCountdown resetAt={usage.resetAt} />
       └── <IpBreakdownTable rows={usage.breakdown} />   — collapsible/expandable
```

State management: local React state (`useState`/`useReducer`) is sufficient at this scope — no global store (Redux/Zustand) required for two components sharing one polled resource.

---

*End of LLD*
