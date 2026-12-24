# Pocket Rankings — Account

Runtime and test projects target .NET 10 LTS. The repository pins the .NET 10 SDK feature line in `global.json`; the official .NET 10 container can build the product without a host SDK installation.

Identity and entitlements service for the Pocket Rankings platform.

Owns:
- One global `PersonId` (GUID) per human, and login/auth for that person.
- Issuance of short-lived signed identity tokens consumed by other
  products (League, Tournament, Player Profile, Web).
- The entitlements table: which `PersonId` has access to which
  product/tier, and where that access came from. Full contract in
  `PocketRankingsPlatform/PLATFORM_AGENTS.md`, Section 2.

## Structure

Matches `PoolLeagueWeb`'s layout: the actual project lives under
`src/PocketRankingsAccount/`, with `docs/` and `tests/` at repo root.

## Running locally

```
cp .env.example .env    # then edit the values, especially ACCOUNT_SECURITY_FOUNDATION_HASH_KEY
docker compose up --build
curl http://localhost:8081/health
```

Visit `http://localhost:8081/Account/Signup` to create an account, or
`/Account/Login` to sign in. Without `ACCOUNT_SECURITY_FOUNDATION_HASH_KEY`
set, both will throw.

Email delivery defaults to `disabled`. For a local-only verification and
recovery walkthrough, set `ASPNETCORE_ENVIRONMENT=Development`,
`ACCOUNT_EMAIL_MODE=sandbox`, and use an `example.test` address. The sandbox
transport refuses real-world destinations. SMTP/provider activation remains
unconfigured and unapproved.

## Status

Authenticated people can open `/Account/Privacy` from the Account home page to request irreversible player-data erasure. The Account and purchases remain active; durable, idempotent product targets are queued for League, Tournament, and Player Profile. A two-minute RS256, purpose/audience/installation-bound directive is dispatched by the disabled-by-default worker to registered private Tournament and Player Profile installations. A verified signed acknowledgement updates durable progress. League remains independently pending. See `docs/PLAYER_DATA_PRIVACY.md`.

The Account database also defines the provider-neutral League/Tournament installation registry and append-only lifecycle history. The tested state machine separates purchase, entitlement, queued provisioning, infrastructure, migration, validation, readiness, immediate cancellation lockout, 61-day retention, legal hold, and evidenced deletion. It does not call a cloud provider or delete infrastructure yet.

Login, verified-email signup, email status/resend, password recovery, and
sessions are implemented and wired to real cookie authentication -- this is a
working auth loop, not a stub. One-time token and reset-session values are
purpose-bound, keyed-hashed, expiring, single-use, and atomically consumed;
password reset revokes every existing session. Durable abuse windows retain
only keyed subject/source hashes. Identity token
issuance (JWT, RS256) is implemented with a published verification key at
`/.well-known/jwks.json`. Tournament and Player Profile now contain separate,
disabled-by-default verification receivers for the privacy directive contract.

The disabled-by-default Player Profile connect flow requires authenticated,
verified email and a current entitlement, uses only an owner-configured callback,
and posts the five-minute signed proof in the form body rather than a URL. During
the beta policy, first connect idempotently grants the documented
`beta_included` Player Profile entitlement. No email or credential is shared.
Tournament player registration uses a different free-player contract. Account
resolves only a ready installation's registry-controlled callback, binds the
five-minute proof to that installation and the
`tournament_player_registration` purpose, and labels access `player_free`.
It does not grant or consume an organizer entitlement. The Tournament receiver
is implemented but both products remain disabled until exact deployment keys
and routing receive separate approval.

Version 0.7.0 adds the Production-mode hosting posture. Deploy with the
standalone `docker-compose.production.yml`, a dedicated private database
and ingress network, exact trusted proxy/hosts, persistent signing key and
encrypted installation-scoped session key ring. See
`docs/PRODUCTION_HOSTING.md` for the secret-mount and recovery contract.
The local Compose manifest publishes Account only on loopback.

Deliberately narrower than PoolLeagueWeb's SecurityFoundationService: no
single-active-session enforcement (a deliberate divergence, not an omission --
see AGENTS.md). Verified Player Profile sign-in and Tournament player
registration are implemented. Tournament Owner sign-in now uses a verified installation-bound handoff and a
private, signed live-entitlement decision. Enable it only after configuring
the exact registry callback, signing key and private gateway.

Not yet wired: Caddy routing / public DNS. The local container is reachable
through a loopback-only mapping; the Production manifest has no published
application or database port. Public routing remains an explicit open decision — see
`PLATFORM_AGENTS.md` Section 1.

Version 0.9.0 implements disabled-by-default installation-level privacy dispatch with leased attempts, a new two-minute bearer per attempt, verified RSA receipt, bounded retries and protected operator replay. Product summary completes only after all known retained installations acknowledge. League remains pending. New player-only handoffs are refused immediately on permanent opt-out.

Version 0.10.0 adds an opt-in Tournament directory, available through a disabled-by-default read endpoint and an audited Account Owner listing page. Existing installations remain private by default. Public catalog access is independent of organizer authorization and contains only the display name and canonical Tournament link. Website is a separate application.

Database hosting: the one-shot migration service reuses existing idempotent schema contracts and stamps its exact release marker. The normal application validates the restricted runtime identity and marker before startup. See docs/PRODUCTION_HOSTING.md.

The authenticated Tournament billing workflow in this candidate is test-only, disabled by default, and uses Account-owned payment history, coupon capacity and signed provider decisions. A dry-run provisioning plan can be validated without allocating real customer resources. See docs/PRODUCTION_HOSTING.md for activation and protected recovery.
