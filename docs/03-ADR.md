# Architecture Decision Records (ADR)
## AI Interactive Chatbot Web Application

Each ADR follows: Context → Decision → Consequences → Alternatives Considered.

---

## ADR-001: Global (App-Wide) Fixed-Window Rate Limiting Instead of Per-User or Per-IP

**Status:** Accepted (confirmed by stakeholder)

**Context:** The app must not exceed 15 requests/minute against GitHub Models. GitHub Models' own limits are enforced *per account/token* — i.e., globally for our app, regardless of how many end users are behind it. A per-IP or per-user limit would not actually protect the shared upstream quota; it would just decide *whose* requests count toward a pool that is, in reality, shared.

**Decision:** Enforce one shared counter (15 requests / 60-second fixed window) across all users. No per-IP or per-user sub-limit is enforced.

**Consequences:**
- (+) Directly matches the real constraint (GitHub Models limits our single PAT, not each visitor).
- (+) Simple to reason about and implement — one counter, not N counters.
- (−) A single very active user can consume the entire shared quota, blocking everyone else. Mitigated only by transparency (per-IP breakdown), not enforcement — an accepted trade-off for MVP.

**Alternatives Considered:**
- *Per-IP limit (e.g., 3 RPM/IP):* Rejected — doesn't match the actual upstream constraint, and adds complexity (IP-keyed limiter state) for a fairness problem that wasn't asked for.
- *Per-user limit (requires auth):* Rejected — contradicts the confirmed "no authentication" requirement.

---

## ADR-002: In-Memory Enforcement + Async PostgreSQL Logging (Split Enforcement from Observability)

**Status:** Accepted

**Context:** The limiter must be fast (every chat request checks it) and the app must also persist a durable, queryable history of requests per IP (confirmed requirement). A single mechanism trying to do both — e.g., hitting PostgreSQL synchronously on every request to both check *and* record the limit — adds latency and a hard DB dependency to the hot path for no real benefit on a single-instance deployment.

**Decision:** Use .NET 10's built-in in-memory `FixedWindowRateLimiter` as the enforcement mechanism (source of truth for "allow/deny, right now"). Separately, write an async, fire-and-forget audit record to PostgreSQL for every request (source of truth for "history and per-IP breakdown").

**Consequences:**
- (+) Enforcement path has zero DB latency.
- (+) PostgreSQL write can be async/batched without affecting user-facing response time.
- (−) In-memory counter and PostgreSQL log can theoretically drift by a few requests during the async write window. Acceptable — the log is for observability/audit, not enforcement.
- (−) Counter resets on process restart (see ADR-004 for why this is acceptable at single-instance scale).

**Alternatives Considered:**
- *PostgreSQL as the sole enforcement mechanism (`SELECT COUNT(*) ... FOR UPDATE`):* Rejected for MVP — adds a synchronous DB round-trip and row-locking to every chat request for a 15 RPM limit that doesn't need that level of rigor. Revisit if multi-instance (ADR-004).
- *Redis-backed counter:* Rejected — unnecessary infrastructure for a single-instance app (see ADR-004).

---

## ADR-003: Fully Anonymous Access (No Authentication)

**Status:** Accepted (confirmed by stakeholder)

**Context:** Confirmed requirement — no login.

**Decision:** No authentication/authorization subsystem. IP address is used only as a display/tracking dimension for the usage breakdown, never as a login identity.

**Consequences:**
- (+) Eliminates an entire subsystem (identity provider, session management, password/token handling) — smaller attack surface, faster to ship.
- (−) No way to enforce fairness or accountability per individual beyond IP address, which is a weak and spoofable identifier (proxies, shared NAT, mobile carriers). Accepted for MVP given the transparency-only (not enforcement) use of IP data.

**Alternatives Considered:**
- *Lightweight anonymous session cookie (no login, just a stable client ID):* Considered but rejected for MVP — adds a moving part not required by any current functional requirement. Could be revisited if per-client (not per-IP) fairness becomes a goal.

---

## ADR-004: Single Server Instance for MVP (No Distributed Cache)

**Status:** Accepted (confirmed by stakeholder)

**Context:** Confirmed deployment scope is one server instance.

**Decision:** Rate limiting state lives in the process memory of the single instance. No Redis, no distributed counter.

**Consequences:**
- (+) Removes an entire infrastructure dependency (cache cluster) with no current need.
- (−) **This decision does not survive horizontal scaling.** If the app is ever deployed across multiple instances behind a load balancer, each instance would enforce its own independent 15 RPM — the *effective* global limit would become `15 × instance count`, silently breaking the "one global limit" requirement.
- **Trigger for revisit:** The moment a second instance is planned, the rate limiter must move to a shared store (Redis, or an atomic PostgreSQL counter) *before* scaling out. This is flagged here explicitly so it isn't missed later.

**Alternatives Considered:**
- *Build on a distributed store from day one:* Rejected — premature for confirmed single-instance scope; adds operational cost (running/monitoring Redis) with zero current benefit.

---

## ADR-005: GitHub Models API for LLM Integration

**Status:** Accepted (confirmed by stakeholder — constraint, not a choice made by this design)

**Context:** GitHub Models is a hosted inference gateway accessed via a Personal Access Token, giving access to multiple models (GPT-4o mini, Llama, Phi, etc.), each with its own rate-limit tier (RPM, RPD, tokens/request, concurrency) set by GitHub. Because those tiers can be as restrictive as ~10 RPM for higher-capability models, our own 15 RPM app-level ceiling is deliberately positioned as a protective front gate.

**Decision:** All LLM calls go through a single server-side `LLMClient` component wrapping the GitHub Models endpoint. The specific model name is a configuration value (`appsettings.json` / environment variable), not hardcoded, since GitHub's per-model limits and availability can change independently of our app.

**Consequences:**
- (+) Swapping models (or even providers, in the future) is a config change, not a code change, provided the new provider is wrapped behind the same `LLMClient` interface.
- (−) The app's 15 RPM figure is a *ceiling we chose to match GitHub's constraint*, not something GitHub guarantees will stay accurate — if GitHub tightens or loosens limits for the configured model, the app's own limit should be revisited.

**Alternatives Considered:**
- *Direct OpenAI or Azure OpenAI API:* Not applicable — GitHub Models was a confirmed constraint, not an open choice.

---

## ADR-006: Reject Immediately (HTTP 429) Instead of Queuing Requests When Limit Is Exceeded

**Status:** Proposed default — flagged for your confirmation (see FRD Open Decision OD-3)

**Context:** When the 15 RPM window is exhausted, the app can either (a) reject the request immediately with a clear "try again in Xs" message, or (b) hold the request in a server-side queue and process it once the window allows, so the user doesn't see an error at all.

**Decision (proposed):** Reject immediately with HTTP 429 and a `Retry-After` value, surfaced in the UI as the reset countdown (this is exactly what FR-2.3 and FR-3.2 describe).

**Consequences:**
- (+) Simple, stateless, predictable. No queue to size, monitor, or time out.
- (+) Matches the stated goal of avoiding user confusion — an explicit "limit reached, resets in 23s" is more transparent than a silently-delayed response the user might mistake for a hang.
- (−) A user right at the boundary must manually retry rather than the system doing it for them.

**Alternatives Considered:**
- *Server-side request queue with delayed processing:* Rejected as default — introduces queue depth limits, per-request timeout handling, and a much harder LLD (what happens if 50 people queue up at once?) for a benefit (no visible error) that's arguably outweighed by the confirmed UX goal of transparency over invisibility.

---

## ADR-007: Server-Sent Events (SSE) for Streaming Chat Responses

**Status:** Proposed default — flagged for your confirmation (see FRD Open Decision OD-2)

**Context:** GitHub Models' underlying chat completion API supports streamed token output. The UI can either wait for the full response (simple) or render tokens as they arrive (better perceived performance, standard modern chat UX).

**Decision (proposed):** Use Server-Sent Events (one-way server→client stream) rather than WebSockets. SSE is sufficient because the client never needs to push data mid-stream, and it's natively supported by both ASP.NET Core minimal APIs and the browser `EventSource`/`fetch` APIs without extra libraries.

**Consequences:**
- (+) Better perceived latency for the user.
- (+) Simpler than WebSockets (no bidirectional connection management needed).
- (−) Slightly more complex client and server code than a plain request/response call. If you'd rather keep MVP simpler, non-streaming is a valid override — flagged explicitly, not assumed.

**Alternatives Considered:**
- *Plain request/response (wait for full answer):* Simpler; remains the fallback if you decide streaming isn't worth the added complexity for MVP.
- *WebSockets:* Rejected — full duplex is unnecessary overhead for a one-directional token stream.

---

## ADR-008: Defer Persistent Chat History to Phase 2

**Status:** Proposed default — flagged for your confirmation (see FRD Open Decision OD-1)

**Context:** You indicated this is genuinely undecided. Persisting full conversation content raises scope beyond what's confirmed (retention policy, potential PII in messages, larger storage growth) and isn't required by any confirmed functional requirement.

**Decision (proposed):** MVP keeps conversation state client-side only (survives page refresh at most, e.g., via in-memory React state — not `localStorage`, to avoid persisting AI conversation content on the user's device unexpectedly). The backend remains stateless with respect to chat *content* (it does log *metadata* — IP/timestamp/outcome — per ADR-002, but not message text).

**Consequences:**
- (+) Avoids committing to a retention/privacy policy for conversation content before it's a confirmed requirement.
- (+) The repository-pattern boundary in the LLD (Section on `IConversationStore`) means Phase 2 can add a PostgreSQL-backed implementation without touching the API contract.
- (−) Users lose their conversation on refresh/close — acceptable for MVP, explicitly not a final answer.

**Alternatives Considered:**
- *Persist all conversations by default:* Rejected as the default — expands privacy/compliance surface without a confirmed requirement driving it.

---

## ADR-009: PostgreSQL Schema for Rate-Limit / IP Audit Log

**Status:** Accepted (confirmed — persistence required)

**Context:** You confirmed request/IP tracking data must survive restarts and keep history.

**Decision:** A single append-only table (`request_log`) stores one row per request to the AI endpoint: IP address, timestamp, and outcome (allowed/rejected). The per-IP breakdown and aggregate usage shown in the UI are computed with a query filtered to the current fixed window (see LLD for exact schema and query).

**Consequences:**
- (+) Simple, append-only table — no update contention, easy to reason about.
- (+) Naturally supports historical reporting later (e.g., "usage over the last 24 hours") even though that's not a current requirement.
- (−) Table grows unbounded over time. A retention/cleanup policy (e.g., purge rows older than 30 days) is recommended and should be confirmed with you — noted as a follow-up, not silently decided.

**Alternatives Considered:**
- *Store only aggregate counters (no per-row IP log):* Rejected — doesn't support the confirmed per-IP breakdown requirement (FR-4), which needs row-level detail.

---

*End of ADR Log*
