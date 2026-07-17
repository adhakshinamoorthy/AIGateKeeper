# High-Level Design (HLD)
## AI Interactive Chatbot Web Application

---

## 1. Component Inventory

| Component | Layer | Responsibility |
|---|---|---|
| `ChatWindow` | React | Renders conversation, input box, send button, streaming response, thinking/error states |
| `UsageWidget` | React | Renders progress bar, %, reset countdown, expandable per-IP table. Polls `GET /api/usage`. |
| `ChatController` (`POST /api/chat`) | ASP.NET Core | Entry point for a chat message. Applies rate-limit middleware, calls `LLMClient`, streams response back. |
| `UsageController` (`GET /api/usage`) | ASP.NET Core | Returns current window's aggregate count, limit, percentage, reset time, and per-IP breakdown. Not itself rate-limited. |
| `RateLimitMiddleware` | ASP.NET Core (built-in) | Enforces global 15/60s Fixed Window limiter in memory. Short-circuits with 429 when exceeded. |
| `AuditLogger` | Application Service | Fire-and-forget writer that records every request outcome to PostgreSQL. |
| `LLMClient` | Application Service | Wraps GitHub Models HTTP API. Handles auth (PAT), model selection, streaming, and error translation. |
| `RequestLogRepository` | Data Access | Reads/writes `request_log` table; computes current-window aggregates and per-IP breakdown. |
| PostgreSQL | Data | Durable store for `request_log`. |
| GitHub Models API | External | Upstream LLM inference. |

---

## 2. Sequence: Normal Chat Request (Under Limit)

```mermaid
sequenceDiagram
    participant B as Browser (React)
    participant MW as RateLimitMiddleware
    participant CC as ChatController
    participant LLM as LLMClient
    participant GH as GitHub Models API
    participant AL as AuditLogger
    participant PG as PostgreSQL

    B->>MW: POST /api/chat {message}
    MW->>MW: check in-memory counter (e.g. 8/15 used)
    MW-->>CC: allowed, forward request
    CC->>LLM: send chat completion request
    LLM->>GH: HTTPS call w/ PAT
    GH-->>LLM: streamed tokens
    LLM-->>CC: streamed tokens
    CC-->>B: SSE stream of AI response
    CC->>AL: log outcome=allowed, ip, timestamp (async, fire-and-forget)
    AL->>PG: INSERT request_log
```

---

## 3. Sequence: Rate Limit Exceeded

```mermaid
sequenceDiagram
    participant B as Browser (React)
    participant MW as RateLimitMiddleware
    participant AL as AuditLogger
    participant PG as PostgreSQL

    B->>MW: POST /api/chat {message}
    MW->>MW: check in-memory counter (15/15 used)
    MW-->>B: HTTP 429 + Retry-After: 23 (seconds)
    MW->>AL: log outcome=rejected, ip, timestamp (async)
    AL->>PG: INSERT request_log
    B->>B: UsageWidget shows "Limit reached — resets in 00:23"<br/>input box disabled
```

---

## 4. Sequence: Usage Widget Refresh

```mermaid
sequenceDiagram
    participant B as Browser (React)
    participant UC as UsageController
    participant MW as RateLimitMiddleware (counter)
    participant RLR as RequestLogRepository
    participant PG as PostgreSQL

    loop every 3-5 seconds
        B->>UC: GET /api/usage
        UC->>MW: read current count + window reset time
        UC->>RLR: get per-IP breakdown for current window
        RLR->>PG: SELECT ip_address, COUNT(*) WHERE window = current GROUP BY ip
        PG-->>RLR: rows
        RLR-->>UC: breakdown list
        UC-->>B: {count:8, limit:15, percent:53, resetAt, breakdown:[...]}
        B->>B: update progress bar, countdown, table
    end
```

**Design note:** The usage widget polls rather than pushes (SSE/WebSocket) — deliberately simple for MVP given a 3–5 second refresh is more than adequate for a human watching a countdown. This can be swapped for a push model later without changing the API contract shape.

---

## 5. API Surface (Overview — full contracts in LLD)

| Method | Path | Rate-Limited? | Purpose |
|---|---|---|---|
| `POST` | `/api/chat` | Yes (15/60s global) | Send a user message, receive AI response (streamed) |
| `GET` | `/api/usage` | No | Current usage snapshot + per-IP breakdown |

---

## 6. Data Flow Summary

1. Every chat request passes through the rate limiter **before** it ever reaches GitHub Models — this is the core protective mechanism (Architecture Goal #1).
2. Every request outcome (not message content) is durably logged, independent of whether the in-memory counter survives a restart.
3. The usage widget reads two sources: the **live in-memory counter** (for speed/accuracy of "right now") and **PostgreSQL** (for the per-IP historical breakdown within the window).

---

## 7. Error Handling Strategy

| Failure | Handling |
|---|---|
| GitHub Models returns 429 (app somehow still exceeded upstream limit) | `LLMClient` catches it, `ChatController` returns a normalized 503 with a generic "AI service temporarily unavailable" message — never leaks raw upstream error details |
| GitHub Models timeout | Configurable timeout (e.g., 30s) in `LLMClient`; on timeout, same normalized error path |
| PostgreSQL unavailable | `AuditLogger` write failures are caught and logged locally (e.g., to file/console) — **must never block or fail the chat response itself**, since audit logging is secondary to the core chat function |
| Malformed/empty user message | Validated client-side and server-side; server returns 400 before it ever reaches the rate limiter or LLM |

---

*End of HLD*
