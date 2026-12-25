# Changelog

## 0.10.0-development — Unreleased

- Added a default-private ready-installation public Tournament catalog with bounded search/pagination and independently validated HTTPS links.
- Added Account Owner consent/title controls with an audited change and current owner/entitlement checks.
- No payment or public activation.

## 0.9.0 — Unreleased

- Version 0.9.0 implements disabled-by-default installation-level privacy dispatch with leased attempts, a new two-minute bearer per attempt, verified RSA receipt, bounded retries and protected operator replay. Product summary completes only after all known retained installations acknowledge. League remains pending. New player-only handoffs are refused immediately on permanent opt-out.
- Database additions: data.privacy_delivery_destinations (exact product/installation route, public receipt pin, enable/validity/revocation); data.privacy_delivery_targets (request/installation composite PK, pending/in_flight/completed/needs_attention, lease/fencing, attempt count, next due, receipt key/completion); data.privacy_delivery_attempts (durable attempt ID, scope FK, timing and bounded outcome/HTTP metadata). Due, lease and attempt-scope indexes, guard_privacy_delivery_attempt trigger and restricted requeue_privacy_delivery(text,text,text) function. Legacy per-product targets/outbox remain authoritative summary. Additive startup migration; preserve evidence on rollback. Never reverse a completed erasure.

## 0.8.0-development — Unreleased

- Added a verified Tournament Owner handoff with a separate registry-controlled callback and an installation-scoped public-key registry.
- Added a private signed decision that checks current ready installation, ownership, verified contact, entitlement, credential generation and exact organizer-proof issuance.
- Additive schema; no automatic entitlement grant, real email, payment, DNS or public deployment.

## 0.7.0-development — Unreleased

- Added fail-closed Production-mode startup with explicit persistent Account
  signing and hash keys, independently encrypted persistent session keys,
  exact trusted proxy and hostname allowlist.
- Added isolated no-host-port Production manifest, mounted secret-file
  settings, unprivileged application container, schema-aware readiness and
  protected cookie configuration. Request-start diagnostics no longer retain
  URL query parameters in deployed Account logs.
- Corrected mobile viewport, landmark and touch-target issues in access
  forms and added basic public page metadata and the shared product favicon.
- No schema changes or live provider, DNS, or Production activation.

## 0.6.0-development — 2026-12-17

- Added Account-registry resolution for ready Tournament installations, including owner-controlled public origins and identity callback URLs.
- Added an installation-bound `tournament_player_registration` proof with explicit `player_free` access, separate from organizer entitlements.
- Kept Account email, passwords, sessions, and payment state out of Tournament while retaining verified-email enforcement and five-minute RS256 proofs.
- Removed the obsolete single configured Tournament callback; each isolated installation now resolves only through Account's lifecycle registry.
- Verified Release tests (22/22), Compose rendering, and the additive PostgreSQL registry columns in a disposable Account stack.

## 0.5.0-development — 2026-12-16

- Added atomic email-backed signup, masked verification status/resend, and a verified-email gate on cross-product identity handoffs.
- Added neutral email-first password recovery with purpose-bound, keyed-hashed, expiring, single-use handoffs and session-revoking password reset.
- Added provider-neutral disabled, Development sandbox, and SMTP transports; real provider activation remains disabled and unapproved.
- Added metadata-only delivery history, suppressions, and durable purpose-separated keyed-hash abuse windows.
- Expanded the Release suite from 11 to 21 tests and synchronized deployment, schema, and handoff documentation.
- Added disabled-by-default fixed-callback Player Profile sign-in, beta entitlement creation at first handoff, and a five-minute signed identity proof delivered by form POST rather than URL.
- Proved the complete Account-to-Player-Profile flow in disposable isolated PostgreSQL stacks; the Account suite now passes 22 tests.

## 0.4.0-development — 2026-09-15

- Added a provider-neutral isolated-product installation registry and append-only lifecycle history.
- Added a tested sequential provisioning/cancellation state machine with immediate access disablement, a 61-day deletion due date, legal holds, and deletion completion evidence.
- Added two-minute RS256 privacy directives bound to purpose, product audience, installation, request, person, issuance, expiry, and unique token ID.
- Kept live network dispatch, cloud-provider execution, League integration, DNS, and deployment disabled pending exact approved destinations and infrastructure decisions.
- Added feature-branch CI validation.
- Updated test tooling to remove two high-severity transitive dependency advisories found by the full-solution scan.

## 0.3.0-development — 2026-09-15

- Added authenticated, password-confirmed permanent player-data opt-out.
- Added durable privacy request, per-product target, preference, outbox, and redacted audit evidence.
- Added automated privacy policy tests and current documentation.

## 0.11.0

- Separate one-shot database bootstrap/ownership and schema migration from the normal application runtime. Add migration-owned release marker, deny privileged runtime connections and enforce explicit grants.

## 0.12.0

- Add isolated test-only recurring Tournament billing, verified provider events, coupon management, audited full refunds, per-installation paid periods and durable dry-run provisioning. Preserve migration/runtime role separation through guarded registry functions.

## 0.12.1

- Upgrade application and test projects, Linux SDK/runtime images and CI to .NET 10 LTS. Pin the 10.0 SDK feature line; replace deprecated trusted-network and PKCS#12 certificate-loading APIs. Preserve product data and encrypted session-key compatibility.

## 0.13.0

- Add a fixture-only host provisioning contract with signed requests, expiring leases, bounded retries, guarded ready registration, payment-aware route access and protected suspension. Keep dry-run behavior when host execution is disabled.
- Show installation readiness in billing. Allow a verified billing administrator to retry an exhausted installation after confirming their password.

## 0.13.1

- Accept Stripe claimable sandbox test credentials alongside standard test keys, while refusing live keys.
- Validate the exact configured Stripe test webhook format. Use the Endive invoice parent to identify the subscription and keep authoritative API reads pinned to Acacia.
