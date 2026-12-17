# AGENTS.md — PocketRankingsAccount

This repo inherits every rule in `PLATFORM_AGENTS.md`
(`PocketRankingsPlatform` repo). This file covers only what's specific to
Account.

## Scope of this product

- Human identity (`PersonId`), authentication, and the entitlements table
  described in PLATFORM_AGENTS.md Section 2.
- Issuing and signing cross-product identity tokens.
- The current-stage entitlement policy (PLATFORM_AGENTS.md Section 3) —
  beta-included access today, real checkout later behind the
  `IPaymentProvider` abstraction (Section 4).

## Explicitly out of scope here

- League, Tournament, or Player Profile domain data. Account never stores
  match results, rosters, or bracket state — only identity and
  entitlement.

## Status

The auth loop is implemented and real, not stubbed: verified-email signup, login, cookie
sessions (with per-request database re-validation via `OnValidatePrincipal`,
matching PoolLeagueWeb's pattern), logout, lockout after repeated failed
attempts, password recovery, and identity token issuance (JWT/RS256, published at
`/.well-known/jwks.json`).

Key files: `Services/PasswordService.cs` (near-verbatim from
PoolLeagueWeb), `Services/AccountSecurityFoundationService.cs` (login/
signup/session logic + token issuance -- the token issuance half has no
League precedent; every design choice there is commented as this file's
own), `Controllers/AccountController.cs` + `Views/Account/*.cshtml`
(minimal, unstyled, functional -- no UI/UX design has happened yet).

**Deliberate divergences from PoolLeagueWeb's SecurityFoundationService,**
each reasoned through rather than accidental:

- **No single-active-session enforcement.** League forces one session at a
  time, appropriate for its shared-terminal context. Account is a general
  identity provider; multi-device login (phone + laptop) is normal and
  expected here, so a person may hold several valid concurrent sessions.
- **No single global IP counter.** Signup, verification resend, and recovery
  use durable fixed windows over keyed, purpose-separated subject and source
  hashes. Credential login retains its separate per-credential lockout.
- **Fixed, not-yet-configurable constants**: lockout threshold (5) and
  duration (15 min, matching League's `LoginBlock`), session inactivity
  window (24h). League reads equivalents from a settings table
  (`cnfg.league_settings`); Account has no settings table yet, so these
  are hardcoded with a comment, per PLATFORM_AGENTS.md Section 8's
  "reversible, cost-free defaults" guidance.
- **No entitlement-granting on signup.** Whether/how a new Account signup
  should receive League/Tournament/Player Profile entitlements (tied to a
  linked PoolLeagueWeb account? granted directly?) has not been designed.
  Signup here creates identity only.

**Identity token issuance is genuinely new** (Section 2.1's "short-lived
signed token" from PLATFORM_AGENTS.md, made concrete): RS256, 5-minute
lifetime (a one-time handoff proof for a redirect, not a bearer token used
on every request -- reconsider if that assumption is wrong), manually
constructed (no JWT library dependency added -- a few dozen lines built
directly on `System.Security.Cryptography`, readable start to finish
rather than a library call). Signing key: a configured PEM if provided,
otherwise an ephemeral in-memory RSA-2048 key regenerated every restart,
with a loud startup warning in the latter case. No other product verifies
a token yet.

**Two required secrets**, documented in `.env.example` with generation
commands: `ACCOUNT_SECURITY_FOUNDATION_HASH_KEY` (required -- login/
signup/sessions throw without it) and `ACCOUNT_TOKEN_SIGNING_PRIVATE_KEY_PEM`
(optional -- falls back to the ephemeral key above).

Email delivery is provider-neutral and fail-closed. `disabled` is the default;
the deterministic `sandbox` transport runs only in Development and refuses all
destinations except `example.test`; SMTP requires an explicit host and sender.
Provider purchase, credentials, DNS/sender activation, real delivery, and
Production deployment remain owner-approval boundaries.

Player Profile connect is also fail-closed and disabled by default. It accepts
only the fixed `player_profile` product token and configured callback, requires
verified email plus current entitlement, and posts the signed identity proof in
an HTTPS form body. Never add a caller-supplied callback or put the proof in a
URL.

Still not implemented, each its own runtime-code phase requiring proposal
+ owner approval per PLATFORM_AGENTS.md Section 8:

- Caddy routing / public DNS for `account.pocketrankings.com` — touches
  PoolLeagueWeb's own repo; see PLATFORM_AGENTS.md Section 1.
- Any other product actually verifying an identity token.
- Entitlement-granting flow (see above).
- No JSON fallback (unchanged from before) — `ConnectionStrings:PostgresDatabase`
  is required.

Build-verified as of 2026-12-17: the Release solution tests pass 22/22. Ready
Tournament installations now supply their own registry-controlled callback,
and free player registration uses a purpose- and installation-bound proof
without granting organizer entitlement. A real
provider, public routing, and deployment have not been activated.

## Player data privacy

Authenticated permanent player-data opt-out is implemented at `/Account/Privacy`. It requires the current password and explicit irreversible confirmation, retains the Account and entitlements, and atomically creates product targets plus outbox records. A short-lived purpose/audience/installation-bound signer exists, but live delivery and acknowledgements remain unactivated; never present a queued request as completed. The installation lifecycle state machine is provider-neutral and must not claim infrastructure deletion until a separately approved executor verifies every isolated resource and expired backup is gone. Read `docs/PLAYER_DATA_PRIVACY.md` before changing this flow.

The automated test project covers privacy policy/service behavior, email
normalization, sandbox refusal, hashed token delivery, neutral recovery, email
configuration, and source contracts. The broader login, session, and identity-token
paths still need dedicated automated and PostgreSQL integration coverage plus a real
Compose walkthrough before Production use.
