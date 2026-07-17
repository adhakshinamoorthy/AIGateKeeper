# Functional Requirements Document (FRD)
## AI Interactive Chatbot Web Application

| | |
|---|---|
| **Version** | 1.0 |
| **Date** | July 17, 2026 |
| **Status** | Draft — Pending Sign-off on Open Decisions (see Section 9) |
| **Author** | Solution Architecture (drafted with Claude) |

---

## 1. Purpose & Scope

This document defines **what** the AI Interactive Chatbot application must do. It does not describe how it is built internally — see the Architecture Document, HLD, and LLD for that.

**In scope:** A web-based chat interface where any visitor (no login) can converse with an AI model. The application protects a shared, rate-limited AI backend (GitHub Models API) and gives every visitor clear visibility into how much of the shared quota is left and when it resets.

**Out of scope (this phase):** User accounts, multi-tenant isolation, persistent per-user conversation history, billing/monetization, mobile native apps.

---

## 2. Glossary

| Term | Meaning |
|---|---|
| **RPM** | Requests Per Minute |
| **LLM** | Large Language Model |
| **GitHub Models** | GitHub's hosted inference API giving access to models (GPT-4o mini, Llama, Phi, etc.) via a Personal Access Token, subject to its own per-account rate limits |
| **Fixed Window** | A rate-limiting algorithm that counts requests in a fixed time bucket (e.g., every 60-second window) and resets the count to zero at the window boundary |
| **Global limit** | One shared quota for the entire application, not per-user or per-IP |

---

## 3. Stakeholders

| Role | Interest |
|---|---|
| Product Owner (Dhakshina) | Defines scope, approves open decisions |
| End Users | Anonymous visitors chatting with the AI |
| Operations | Keeps the app inside GitHub Models' own rate limits to avoid the app being throttled or blocked upstream |

---

## 4. Background & Problem Statement

GitHub Models enforces its own rate limits per account/token — typically expressed as requests-per-minute, requests-per-day, and tokens-per-minute, varying by model tier. If the chatbot forwards every visitor's message straight to GitHub Models with no gate of its own, concurrent visitors can collectively exceed GitHub's limit, causing GitHub to return HTTP 429 errors that surface as broken, confusing failures to users who did nothing wrong.

The application therefore needs its **own** front-door limiter (15 RPM, shared globally) that is stricter than or equal to GitHub's actual limit, so the app fails predictably and transparently — not GitHub's API failing unpredictably underneath it.

---

## 5. Functional Requirements

### FR-1: Chat Interaction
- FR-1.1: A user can type a message into a chat input box and submit it.
- FR-1.2: The system sends the message to the configured LLM (via GitHub Models API) and displays the response in the chat window.
- FR-1.3: The chat window shows a running conversation (user + AI messages) for the current browser session only (see Section 9 — persistence is an open decision).
- FR-1.4: While the AI is generating a response, the UI shows a visible "thinking / generating" state.
- FR-1.5: If the AI call fails (timeout, GitHub Models error, network issue), the UI shows a clear, human-readable error message and allows retry.

### FR-2: Global Rate Limiting
- FR-2.1: The system enforces a single, application-wide limit of **15 requests per minute** across *all* users combined — not per user, not per IP.
- FR-2.2: The limiter uses a fixed 60-second window. When the window closes, the counter resets to zero and a new window begins.
- FR-2.3: Once 15 requests have been accepted in the current window, the 16th+ request is rejected immediately (HTTP 429) with a message telling the user when the limit resets.
- FR-2.4: The rate limit applies only to the AI chat endpoint (the endpoint that calls GitHub Models), not to static assets or the usage-status endpoint itself.

### FR-3: Usage Visibility (UI)
- FR-3.1: The UI displays the current global usage as a progress bar and a percentage (e.g., "8 / 15 used — 53%").
- FR-3.2: The UI displays a live countdown to the next window reset (e.g., "Resets in 00:23").
- FR-3.3: The usage indicator updates automatically without the user needing to send a chat message (background refresh).
- FR-3.4: When the limit is reached, the input box is visibly disabled/flagged, and the reset countdown is prominent, so the user understands *why* they can't chat rather than seeing a generic error.

### FR-4: Per-IP Usage Breakdown (Transparency)
- FR-4.1: The system records, for every request to the AI endpoint, the caller's IP address, timestamp, and whether the request was allowed or rejected.
- FR-4.2: The UI provides an expandable view showing, for the current window, how many requests each distinct IP address has made — so a user seeing "15/15 used" can understand it was consumed by multiple people, not a bug.
- FR-4.3: This breakdown is informational only — it does **not** enforce a per-IP cap; the only enforced limit is the global 15 RPM (FR-2).
- FR-4.4: IP addresses shown in the breakdown are truncated/partially masked in the UI (e.g., `203.0.113.xxx`) to reduce privacy exposure while still letting users distinguish "many people" from "one person."

### FR-5: No Authentication
- FR-5.1: The application requires no sign-up, login, or account of any kind. Anyone with the URL can use it, subject to the shared rate limit.

### FR-6: Access to AI Model
- FR-6.1: The backend authenticates to GitHub Models using a server-side Personal Access Token (PAT). The token is never exposed to the browser/client.
- FR-6.2: The specific model used (e.g., `gpt-4o-mini`) is a configuration value, not hardcoded, so it can be changed without a code change.

---

## 6. Non-Functional Requirements

| Category | Requirement |
|---|---|
| **Availability** | Single-instance deployment for MVP (per confirmed scope); no HA/failover requirement at this stage — documented as a known limitation, not a gap. |
| **Performance** | Usage-status endpoint must respond in <200ms (it's a local read, not an LLM call). Chat responses depend on GitHub Models' own latency and are streamed to the user where possible so perceived latency is low. |
| **Security** | GitHub PAT stored as a server-side secret (never in client code, never in source control). All traffic over HTTPS. |
| **Privacy** | IP addresses are stored only for rate-limit transparency/audit, retained for a bounded period (see ADR-009), and partially masked in the UI. |
| **Observability** | Every AI request (allowed or rejected) is logged with enough detail to reconstruct the per-IP breakdown and to audit usage over time. |
| **Portability** | No dependency on a specific cloud provider; runs anywhere .NET 10 + PostgreSQL can run. |

---

## 7. User Stories

**US-1** — *As a visitor*, I want to chat with an AI without creating an account, so I can get value immediately.
- Acceptance: Opening the app shows a chat box with no login prompt.

**US-2** — *As a visitor*, I want to see how much of the shared AI quota is left and when it resets, so I'm not confused when the app suddenly won't respond.
- Acceptance: A progress bar with percentage and a live reset countdown is visible at all times.

**US-3** — *As a visitor whose request was rejected*, I want to understand why, so I don't think the app is broken.
- Acceptance: On HTTP 429, the UI shows "Limit reached — resets in Xs" rather than a generic error.

**US-4** — *As a visitor*, I want to see that the limit was used up by many different people (not just me), so I trust the system is fair.
- Acceptance: Expanding the usage panel shows a per-IP hit count for the current window.

---

## 8. Out of Scope (This Phase)

- User authentication / accounts
- Persistent, resumable conversation history across sessions (see open decision below)
- Multi-region / multi-instance deployment and distributed rate limiting
- Billing, quotas per user/tenant
- Admin dashboard (beyond the basic usage/IP breakdown exposed to all users)
- Content moderation / abuse filtering beyond the rate limiter itself

---

## 9. Open Decisions Requiring Sign-off

> These were explicitly flagged as **not yet decided** rather than assumed, per your instruction. The Architecture/HLD/LLD documents are designed so either answer can be adopted without a redesign.

| # | Decision | Recommendation | Why |
|---|---|---|---|
| OD-1 | Should chat conversations persist permanently (resumable history)? | **Defer to Phase 2.** Keep conversation state client-side (in-memory/session) for MVP. | Reduces MVP scope and avoids storing conversational content (privacy/compliance surface) before it's a confirmed requirement. Rate-limit/IP tracking (which *is* confirmed) already justifies the PostgreSQL dependency, so adding chat history later is additive, not a new dependency. |
| OD-2 | Should AI responses stream token-by-token or return complete? | **Streaming (SSE)** proposed as default. | Standard modern chat UX; reduces perceived latency. Flagging so you can override to simple request/response if you'd rather keep the LLD simpler. |
| OD-3 | Behavior when limit is exceeded: reject immediately vs. queue requests? | **Reject immediately with 429 + Retry-After.** | Simpler, predictable, matches "avoid confusing the user" goal from your requirements — a queued request with unknown wait time is arguably more confusing. See ADR-006 for full trade-off. |

---

*End of FRD*
