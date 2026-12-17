# Current Release Handoff

Branch: `codex/account-verified-email-access`
Development version: 0.5.0
Deployment: none; no DNS, Sandbox, Production, tag, or GitHub Release.

Implemented in this candidate: atomic username/password/email signup, masked email status and resend, verified-email requirement for cross-product identity handoffs, neutral email-first password recovery, short-lived one-time recovery-to-reset exchange, session-revoking password reset, provider-neutral disabled/sandbox/SMTP transports, metadata-only delivery history, suppression storage, and durable keyed-hash abuse windows. Sandbox is Development-only and accepts only `example.test`; email defaults to disabled.

Previously implemented and retained: authenticated Account home, password-confirmed irreversible player-data opt-out, durable preference/request/three product targets, pending outbox messages, redacted audit entry, processing-status UI, a short-lived signed privacy-directive contract, an isolated-product installation/lifecycle schema, and a tested provider-neutral lifecycle state machine.

Not implemented: live signed outbox dispatch, acknowledgement persistence in Account, automatic completion, retry/dead-letter worker, operational alerting, cloud/DNS/payment-provider execution, and League consumer. Exact Tournament and Player Profile network destinations have not been approved. Until all in-scope targets acknowledge, the UI must remain processing and no erasure may be described as complete.

Verified 2026-12-16: Release build/tests passed 21/21; the full solution
advisory scan reported no vulnerable packages; Compose configuration resolved;
an isolated PostgreSQL 16 stack created all 18 Account tables; fictional
cookie-authenticated signup, Development sandbox verification delivery, neutral
recovery delivery, keyed abuse windows, restart/idempotency, aggregate data
survival, and health 200 all passed. The disposable stack and volume were then
removed.

Before deployment, browser/accessibility, restore, and load/security evidence
remain required. Container logs also confirmed two known launch blockers:
Production needs a durable encrypted ASP.NET Data Protection key ring and a
non-ephemeral identity-signing key. A real email provider, credentials,
sender/DNS activation, legal/privacy copy approval, public routing, those key
secrets, and Production deployment have not been approved.
