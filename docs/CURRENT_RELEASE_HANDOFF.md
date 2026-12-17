# Current Release Handoff

Branch: `codex/account-verified-email-access`
Development version: 0.6.0
Deployment: none; no DNS, Sandbox, Production, tag, or GitHub Release.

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

Before deployment, browser/accessibility, restore, and load/security evidence
remain required. Container logs also confirmed two known launch blockers:
Production needs a durable encrypted ASP.NET Data Protection key ring and a
non-ephemeral identity-signing key. A real email provider, credentials,
sender/DNS activation, legal/privacy copy approval, public routing, those key
secrets, and Production deployment have not been approved.
