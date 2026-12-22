# Current Release Handoff

Branch: `codex/tournament-owner-access` (stacked on `codex/production-security-hardening`)
Development version: 0.8.0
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
and verified delivery, approved private Organizer activation, privacy
dispatch/acknowledgements, operational alerting, full security-header/legal
review, and public promotion approval. Local validation is evidence only.

## 0.8.0 Tournament Owner access

Verified Account identity and installation ownership, current entitlement, ready state and configured key are required for a browser-bound five-minute organizer proof. The private signed decision checks the exact proof's purpose/installation, current credential generation and key validity. The registry/issued-proof changes are additive and disabled until the private route and exact key are provisioned. Public deployment, provider activation and delegated access remain separate.

Verified 2026-12-22 in a disposable local Production-mode HTTPS fixture:

- Account Release tests 48/48 and Tournament 100/100, no known vulnerable packages from the configured NuGet sources.
- Valid Owner sign-in, wrong browser/owner denial, concurrent callback replay (exactly one accepted), anonymous access and missing CSRF refusal, conflicting first Owner, local logout and expiry.
- The private endpoint is unavailable from public ingress. Current entitlement, cancellation, key revocation and Account credential-generation changes deny immediately; Account outage blocks organizer actions while public pages remain available. Recreated apps retained valid local sessions and schema.
- Actual Owner creates a private event and competition, opens registration, free player registers independently, and player cannot read or mutate organizer operations. Local role revocation refuses subsequent handoff.
- Browser workflows at 1440x900, 390x844 and 844x390 had no document overflow or page-script error; mobile checkbox menu is keyboard-operable, and actual browser player registration works.
- Mobile Lighthouse on Organizer sign-in and authenticated dashboard scored 100 in Performance, Accessibility, Best Practices, SEO and Agentic Browsing. Authenticated back/forward cache was unavailable on the protected no-store screen. The public report was valid and complete despite a Windows Chrome launcher temporary-folder cleanup error.
- Fifty authenticated live access checks after recreation: median 12.6 ms, maximum 38.5 ms, all successful. This is a bounded local observation, not remote capacity certification.
- Protected custom-format mode-0600 backup restoration matched the source inventory. No public app/database ports; only the disposable loopback TLS proxy was published. No sensitive/unhandled diagnostic markers detected. All fixture resources and temporary keys removed. Remote Sandbox, production keys, public routing, real email and Stripe remain unactivated.

Account 0.8.0 final local image: `sha256:3bf9d29f9de2998e812b18843f882004b2e275797d77d3f4892376db68ef66ec`. Backup restored two fictional people, one installation, one organizer key and 14 organizer-purpose issuances.
