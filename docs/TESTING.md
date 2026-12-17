# Testing

Run `dotnet test PocketRankingsAccount.slnx -c Release`.

Version 0.6.0 has 22 automated tests. In addition to the privacy request,
signed-directive, and lifecycle coverage, they verify mailbox normalization,
malformed-input rejection, Development sandbox destination refusal, hashed
verification-token delivery, neutral unknown-account recovery, fail-closed
sandbox configuration, fixed callback allowlisting, form-body handoff, and
required schema/controller security contracts.

The 0.6.0 contract tests additionally prove that Player Profile retains its
fixed callback while Tournament destinations resolve only from a ready,
known installation. Unknown installation keys and browser-supplied product
URLs are refused. Source contracts require purpose and installation claims.

For a deterministic local email walkthrough, use Development plus
`ACCOUNT_EMAIL_MODE=sandbox` and only `example.test` destinations. Never use a
real destination in automated tests, local development, or SB.

The 2026-12-16 isolated PostgreSQL 16 walkthrough proved schema creation,
fictional cookie-authenticated signup, Development sandbox verification and
recovery delivery metadata, keyed abuse windows, health, and restart
idempotency. It intentionally did not expose or consume a raw email token and
removed the disposable stack and volume afterward.

The 2026-12-17 cross-product walkthrough additionally proved the fixed
Account-to-Player-Profile handoff, beta entitlement, issued proof, one-time
receipt, profile reuse, and authorized local session. It used only fictional
data and a disposable RSA pair; both isolated stacks, volumes, and key files
were removed.

The 2026-12-17 Tournament-registration schema walkthrough built the exact
Account image, started isolated PostgreSQL 16, and verified the additive
`public_origin` and `identity_callback_url` installation-registry columns.
Real email, DNS, provider credentials, and Production delivery remained off.

Full browser verification/consumption and privacy workflows,
identity-handoff receivers, live delivery/acknowledgement/retry handling,
accessibility, responsive browser checks, encrypted key-ring persistence,
restore exercises, and load/security gates remain required before launch.
