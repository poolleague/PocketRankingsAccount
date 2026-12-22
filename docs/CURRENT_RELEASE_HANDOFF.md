# Current Release Handoff

Branch: `codex/production-security-hardening` (stacked on `codex/tournament-player-registration`)
Development version: 0.7.0
Deployment: disposable local Production-mode certification only; no public
DNS, remote Sandbox, Production, tag, or GitHub Release.

Implemented in this candidate: atomic username/password/email signup, masked email status and resend, verified-email requirement for cross-product identity handoffs, neutral email-first password recovery, short-lived one-time recovery-to-reset exchange, session-revoking password reset, provider-neutral disabled/sandbox/SMTP transports, metadata-only delivery history, suppression storage, and durable keyed-hash abuse windows. Sandbox is Development-only and accepts only `example.test`; email defaults to disabled.

Also implemented: disabled-by-default Player Profile connect with a fixed
configured callback, verified-email and current-entitlement enforcement,
idempotent beta-included entitlement on first connect, and a five-minute RS256
identity proof delivered in an auto-submitted form body. The proof contains
PersonId and display name, never email or credentials.
Tournament uses a separate disabled-by-default player-registration purpose;
its callback is resolved from the ready installation registry rather than a
single configured destination.

Version 0.6.0 replaces the single Tournament callback with a ready-installation
registry lookup. Free player registration receives an installation-bound,
five-minute `tournament_player_registration` proof with `player_free` access;
it neither grants nor consumes the operator's organizer entitlement. The
Tournament consumer now verifies and consumes this proof on its separate branch.

Previously implemented and retained: authenticated Account home, password-confirmed irreversible player-data opt-out, durable preference/request/three product targets, pending outbox messages, redacted audit entry, processing-status UI, a short-lived signed privacy-directive contract, an isolated-product installation/lifecycle schema, and a tested provider-neutral lifecycle state machine.

Not implemented: live signed outbox dispatch, acknowledgement persistence in Account, automatic completion, retry/dead-letter worker, operational alerting, cloud/DNS/payment-provider execution, and League consumer. Exact Tournament and Player Profile network destinations have not been approved. Until all in-scope targets acknowledge, the UI must remain processing and no erasure may be described as complete.

Verified 2026-12-17: Release build/tests passed 22/22; the full solution
advisory scan reported no vulnerable packages; Compose configuration resolved;
an isolated PostgreSQL 16 stack created all 18 Account tables; fictional
cookie-authenticated signup, Development sandbox verification delivery, neutral
recovery delivery, keyed abuse windows, restart/idempotency, aggregate data
survival, and health 200 all passed. The disposable stack and volume were then
removed.

A second disposable two-product walkthrough proved Account login 302, fixed
Player Profile connect form 200, callback 302, authorized management 200, beta
entitlement creation, issued-token evidence, one profile reused across repeat
handoffs, and distinct keyed one-time receipts/local sessions. Both stacks,
volumes, and the disposable RSA files were removed.

## 0.7.0 hosting-hardening evidence

- Fail-closed startup now requires stable RSA signing and keyed account
  security material, a protected mounted encrypted persistent session key
  directory, exact trusted proxy IP, stable installation ID and hostname
  allowlist. See `docs/PRODUCTION_HOSTING.md`. No schema changes.
- Release tests: 36/36 passed. Encrypted key ring survives app recreation,
  isolates application IDs, rejects plaintext keys and supports previous
  certificate overlap with an explicit recovery certificate.
- Final 390×844 local mobile Lighthouse: Account home, signup and login
  scored 100 in Performance, Accessibility, Best Practices and SEO after
  fixing viewport, main landmark, tap-target size, favicon and metadata.
- Validated local application image ID: `sha256:76e8a48d3f113820aa35a793cc8ff9c5e1d4fae5b3829b9404b386d982c2fc6a`.
- Local Production-mode HTTPS fixture: non-root application, private database
  network, no app/database host ports, HSTS, spoofed HTTPS header refused
  from an untrusted peer, unknown host refused. Account signup, authorized
  session and signed handoffs to Profile and Tournament passed. Email
  transport was disabled and only a fictional fixture contact was explicitly
  verified for that handoff test.
- App recreation preserved Account's JWKS, authenticated cookies and data.
  Database stop left liveness 200, readiness 503, then restart restored
  readiness. Mode-0600 backup restored to a separate temporary database
  with the expected 18 tables and three fictional identities.
- During the final private TLS 250-event Tournament/Profile load, maximum
  sampled Account readiness was 65 ms; Profile directory 23 ms and Tournament
  readiness 10 ms. Every projection applied successfully in 125.8 seconds
  on the final rebuilt images.

Before public deployment, complete the actual remote Sandbox gate, persistent
Production secret custody, proxy and DNS, real email provider/sender approval
and verified delivery, organizer identity and entitlement handoff, privacy
dispatch/acknowledgements, operational alerting, full security-header/legal
review, and public promotion approval. Local validation is evidence only.
