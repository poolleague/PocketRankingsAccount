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

Version 0.7.0 adds 14 automated hosting-security cases to the 22 prior
cases (36 total): explicit trusted proxy and host allowlist, required and
distinct hashes, RSA key size and public/private separation, encrypted ring
persistence across recreation, installation isolation, certificate overlap,
and plaintext/missing certificate refusal.

The local Production-mode walkthrough exercised verified Account proof
consumption, encrypted session/signing-key persistence, database outage,
private TLS transport and protected restoration. Complete the exact remote
Sandbox browser/security/accessibility/load gate, privacy dispatch and
acknowledgement handling, and real email/provider activation before launch.

Version 0.8.0 adds 12 cases (48 total) for exact organizer callback, canonical installation, signed field binding, tampering, wrong key, private-key rejection and time-window refusal. Local acceptance includes purpose/installation/owner mismatch, browser-state replay, current entitlement, cancellation, key/generation revocation, private route exclusion, outage and protected backup/restore. Use only fictional data and temporary keys.

Version 0.9.0: Added seven cases for signed acknowledgement purpose/scope, wrong identity/key/attempt, expiry/tamper, and exact HTTPS host/path. Final integration inventory includes three product destinations, concurrent replay, invalid receipt, outage/retry and retained League pending; recovery and load are documented in the handoff. Release suite: 55 cases.

Account 0.10.0 adds 15 catalog tests (70 total), covering canonical installation origin, title bounds, malformed/foreign/wrong-host refusal, disabled default, slug and query constraints. Full local acceptance checks real authenticated opt-in/unlisting, owner conflict/entitlement, public privacy-safe DTO, keyset pagination, backup restore, Account outage and Website integration.

Version 0.11.0 validates the migration-only entrypoint, protected migration/bootstrap mounts, explicit role ownership and runtime release-marker check. The integration gate must prove fresh provisioning and legacy ownership transfer, exact role ACLs, failed DDL/truncate/operator actions under the runtime identity, protected pre/post restoration and the normal cross-product product workflows with restricted roles. Test only fictional protected data and temporary certificates.

0.12.0 Release validation includes configuration denial, protected references and scope, webhook signature/timestamp/tamper refusal, deterministic fixture and mocked Stripe fixed-price/signed snapshot contract, and restricted registry functions. The integrated fictional TLS fixture covers legacy migration, Account verification, Admin scope and CSRF, coupon reservation/exhaustion, duplicate checkout, verified payment and history, independent paid expiry, dry-run queue, cancellation, refund, 61-day retention, protected pre/post restore and responsive browser checks. Provider tests are mocked and no actual provider credentials or external charges are used.

Version 0.12.1 targets `net10.0` in application and test projects and validates the pinned .NET 10 SDK, supported hosting-security APIs, Linux .NET 10 container, previous-candidate upgrade, encrypted session/antiforgery continuity, proxy spoofing, availability, responsive browser and protected recovery checks. Preserve the complete 90-case Release inventory.

Version 0.13.0 adds 11 focused Release cases to the 90-case predecessor. The isolated fixture checks signed request body/time binding, durable nonce replay refusal, superseded leases, sequential reports, cancellation races, capacity, bounded retry, Admin current-password and CSRF controls, private-by-default catalog, two independent installs, protected restores, route outage behavior, responsive browser and bounded load. Use only fictional purchases, temporary certificates and loopback TLS. Run the independent Platform standard-library executor tests.

Version 0.13.1 adds eight focused cases to the 101-case predecessor. Verify claimable and standard test key formats, live-key rejection, exact webhook version selection and Endive invoice parents against authoritative pinned Stripe API reads. Use only Stripe test instruments, fictional contacts, private local TLS and a signed loopback relay. Never run performance load against Stripe's sandbox.
