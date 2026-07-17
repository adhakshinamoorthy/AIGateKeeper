# Architecture Document
## AI Interactive Chatbot Web Application

| | |
|---|---|
| **Version** | 1.0 |
| **Date** | July 17, 2026 |
| **Related docs** | FRD (01), ADR (03), HLD (04), LLD (05) |

---

## 1. Architecture Goals

1. **Protect the shared LLM quota.** The app's own 15 RPM global gate must trip *before* GitHub Models' upstream limit does, so failures are predictable and owned by our app, not leaked as raw upstream 429s.
2. **Transparency over cleverness.** Users should always be able to see *why* they can or can't chat right now. This drives the usage-widget requirement more than any technical concern.
3. **Right-sized for single-instance MVP.** No distributed infrastructure (Redis, message queues, multi-region DB) until there's an actual scaling trigger. Every extra moving part is a cost with no current benefit.
4. **Anonymous by design.** No auth subsystem to build, secure, or maintain in this phase.
5. **Keep the door open for Phase 2** (persistent chat history, multi-instance) without today's decisions forcing a rewrite — achieved via clean interface boundaries (repository pattern, injectable rate-limit store).

---

## 2. Technology Stack & Rationale

| Layer | Choice | Rationale |
|---|---|---|
| Backend | **C# 14 / .NET 10**, ASP.NET Core Minimal API | Native `System.Threading.RateLimiting` (built into .NET) provides a production-grade Fixed Window limiter out of the box — no third-party rate-limiting library needed. Minimal API keeps a small surface area appropriate for ~2-3 endpoints. |
| Frontend | **React (JS)** | Confirmed stack. SPA is a natural fit for a chat interface with a live-updating usage widget. |
| AI/LLM | **GitHub Models API** (PAT-based) | Confirmed constraint. Accessed server-side only. |
| Database | **PostgreSQL** | Confirmed as required — needed for persisted rate-limit/IP audit log (per your decision), not for chat content in MVP. |
| Hosting | **Single server instance** | Confirmed scope. Enables in-memory rate-limit enforcement (fast, simple, no distributed cache). |

---

## 3. System Context

```mermaid
flowchart LR
    U1((Visitor A - Browser))
    U2((Visitor B - Browser))
    U3((Visitor N - Browser))
    APP[Chatbot Web App<br/>React SPA + ASP.NET Core API<br/>Single Instance]
    DB[(PostgreSQL<br/>Rate-limit / IP audit log)]
    GH[GitHub Models API<br/>External LLM Inference]

    U1 -->|HTTPS| APP
    U2 -->|HTTPS| APP
    U3 -->|HTTPS| APP
    APP -->|log every request| DB
    APP -->|forwards only if under<br/>15 RPM global gate| GH
    GH -->|AI response| APP
```

Key point: **every browser talks only to our API**, never directly to GitHub Models. This is what makes the global gate enforceable.

---

## 4. High-Level Component View

```mermaid
flowchart TB
    subgraph Client["React SPA"]
        ChatUI[Chat Window]
        UsageWidget[Usage Widget<br/>progress bar + reset timer + IP table]
    end

    subgraph Server["ASP.NET Core (.NET 10) - Single Instance"]
        MW[Rate Limit Middleware<br/>Fixed Window, 15/60s, in-memory]
        ChatEndpoint[POST /api/chat]
        UsageEndpoint[GET /api/usage]
        LogWriter[Async Audit Logger]
        LLMClient[GitHub Models Client]
    end

    PG[(PostgreSQL)]
    GHM[GitHub Models API]

    ChatUI --> ChatEndpoint
    UsageWidget -->|poll every N sec| UsageEndpoint
    ChatEndpoint --> MW
    MW -->|allowed| LLMClient --> GHM
    MW -->|allowed or rejected| LogWriter --> PG
    UsageEndpoint -->|reads current window +<br/>per-IP breakdown| PG
    UsageEndpoint -->|reads live counter| MW
```

---

## 5. Cross-Cutting Concerns

### 5.1 Rate Limiting Strategy
- Enforced **in-memory** using .NET 10's built-in `FixedWindowRateLimiter`, configured with `PermitLimit = 15`, `Window = 60s`, applied globally (single partition key, not per-user) — this directly implements the "one global limit shared by everyone" decision.
- In-memory is safe *because* this is confirmed single-instance. If the app ever scales horizontally, this becomes the #1 thing that must change (see ADR-004).

### 5.2 Observability / Audit Trail
- Every request to `/api/chat` — allowed or rejected — is written asynchronously to PostgreSQL (IP, timestamp, outcome). This is the source of truth for the per-IP breakdown UI and gives a persisted history (per your confirmed decision), independent of the in-memory counter which resets on restart.
- The in-memory counter and the PostgreSQL log are **eventually consistent by design**: the counter is the fast enforcement path; the log is the durable observability path. A short reconciliation query (count of "allowed" rows in the current window) can double-check the in-memory counter if ever needed, but is not on the hot path.

### 5.3 Secrets Management
- GitHub PAT is read from environment variables / .NET User Secrets (dev) or a proper secret store (prod) — **never** committed to source control, never sent to the browser.

### 5.4 Error Handling
- Upstream GitHub Models errors (429, 5xx, timeout) are caught server-side and translated into a consistent app-level error contract — the browser never sees raw GitHub error payloads.

### 5.5 Privacy
- IP addresses are the only "identity" the system tracks. They are masked in the UI and retained on a bounded schedule (see ADR-009) — this is a deliberate minimal-data-footprint choice appropriate for an anonymous-access app.

---

## 6. Non-Functional Requirement Mapping

| NFR (from FRD) | Architectural Mechanism |
|---|---|
| Usage endpoint <200ms | Reads from in-memory counter + a lightweight PostgreSQL aggregate query, no LLM call involved |
| Predictable failure under load | App-level 15 RPM gate trips before GitHub Models' own limit does |
| No upstream secret leakage | PAT confined to server-side `LLMClient` component only |
| Auditable usage | Async durable log to PostgreSQL, independent of in-memory state |
| Low operational footprint | No Redis, no message broker, no auth provider — single deployable unit + single DB |

---

## 7. Known Limitations (Explicitly Accepted for MVP)

- **Single point of failure**: one server instance means one outage = full downtime. Acceptable per confirmed scope; flagged for Phase 2 if uptime requirements change.
- **In-memory counter resets on deploy/restart** — briefly allows a fresh 15 requests right after a restart. Low-impact given the low overall volume, but noted as a trade-off (see ADR-002).
- **No horizontal scalability** without introducing a distributed rate-limit store (e.g., Redis or a PostgreSQL-backed atomic counter) — explicitly deferred, not forgotten (see ADR-004).

---

*End of Architecture Document*
