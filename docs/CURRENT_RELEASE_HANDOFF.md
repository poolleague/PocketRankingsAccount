# Current Release Handoff

Branch: `codex/stripe-claimable-sandbox` (stacked on isolated Tournament provisioning)
Development version: 0.13.1
Deployment: claimable Stripe test candidate uses disposable local Production-mode validation. The previous least-privilege candidate completed private remote certification. Public DNS, Production, tag and GitHub Release remain pending.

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

Privacy dispatch and acknowledgement are implemented and locally validated in 0.9.0. Actual private destination activation, cloud/DNS/payment-provider execution and League consumer remain pending. Until every product acknowledges, the request remains processing or needs attention.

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

## 0.9.0 privacy delivery candidate

Version 0.9.0 implements disabled-by-default installation-level privacy dispatch with leased attempts, a new two-minute bearer per attempt, verified RSA receipt, bounded retries and protected operator replay. Product summary completes only after all known retained installations acknowledge. League remains pending. New player-only handoffs are refused immediately on permanent opt-out.

Database additions: data.privacy_delivery_destinations (exact product/installation route, public receipt pin, enable/validity/revocation); data.privacy_delivery_targets (request/installation composite PK, pending/in_flight/completed/needs_attention, lease/fencing, attempt count, next due, receipt key/completion); data.privacy_delivery_attempts (durable attempt ID, scope FK, timing and bounded outcome/HTTP metadata). Due, lease and attempt-scope indexes, guard_privacy_delivery_attempt trigger and restricted requeue_privacy_delivery(text,text,text) function. Legacy per-product targets/outbox remain authoritative summary. Additive startup migration; preserve evidence on rollback. Never reverse a completed erasure.

Private Sandbox, public DNS, real email/payment and Production activation remain separately approved.

Verified 2026-12-22 in disposable Production-mode PostgreSQL/TLS fixtures for Account, one Player Profile and two independent Tournament installations.

- Release suite totals: Account 55/55, Player Profile 50/50, Tournament 102/102. NuGet advisory scans reported no known vulnerable packages from configured sources.
- Actual Account irreversible opt-out with current-password verification and CSRF; concurrent first submissions produced one request. Both separate Tournament registrations and Profile session/aggregate were created through real handoff flows. Erasure removed player links, sessions, aggregates, inbox source identifiers and queued result projections while retaining event/entrant records, anonymized label and independent organizer identity.
- One Tournament receiver was unavailable; the other two acknowledged before it recovered and retried. Invalid receipt key failed closed into Needs attention; controlled retry accepted a fresh signed duplicate. Private direct wrong-purpose/installation returned 401, conflicting request/person 409, valid duplicate 200. A signed future result was refused as suppressed_privacy. New player-only Account handoffs stopped immediately after opt-out.
- Recreated the application after an expired lease; a new fenced attempt recovered. The eighth failed attempt moved to Needs attention and audited operator requeue recovered it. New destination discovery materialized all known requests; an unconfigured third Tournament stayed pending and private status reported HTTP 503. League stayed pending throughout.
- Restored mode-0600 pre-erasure backups of Player Profile and one Tournament, then replayed durable completed Account directives before reopening the fixture. Suppression and non-identifying receipts were recreated.
- Bounded actual worker load: 20 requests, 60 matching signed acknowledgements, zero load failures, 40.4 seconds. Maximum sampled readiness: Account 32.8 ms, Profile 28.3 ms, Tournament installations 25.4 and 19.8 ms. Local observation only.
- Authenticated Account consent and status were checked at 1440x900, 390x844 and 844x390, including keyboard confirmation, wrong-password refusal and no document overflow/script errors. Both mobile Lighthouse audits scored Performance 100, Accessibility 100, Best Practices 100, Agentic Browsing 100, SEO 90 (missing meta description on private page). Back/forward cache is unavailable on authenticated no-store pages.
- Final protected restore matched all four database inventories. Account retained 24 fictional requests, 96 installation targets, 82 attempt rows and three destinations. Each consumer retained 24 suppressions/receipts; Profile retained zero profiles; each Tournament retained its original event and zero person links. Final private aggregate: 72 acknowledged, 24 unconfigured pending, 24 League pending; no in-flight or needs-attention targets. No app/database host port or detected sensitive/unhandled diagnostic markers. Disposable stacks, backups, networks and keys removed.

Final validated local account image: `sha256:2fb4d0df4e4f5abe36c99e836ed54f38162e6975c3a5c464e795746b83386608`.

## 0.10.0 Website-backed Tournament catalog

The additive default-private listing fields, bounded live public endpoint and audited authenticated Owner opt-in/unlisting workflow are implemented. The catalog uses ready installation state, verified active owner, current entitlement and canonical HTTPS slug/domain. No Account contact, private origin, internal identifier, payment, or role data is exposed. Account is the authority; Website reads the fixed endpoint and independently validates public URLs. Exact routing, real payment/email, public activation and remote Sandbox remain separately approved.

### Verified local acceptance (2026-12-22)

- Release suite 70/70, no known vulnerable NuGet packages from configured advisory sources; Account and Website Release images built successfully.
- Started the previously validated 0.9.0 Account image first, created two fictional verified owners and three legacy installations, took a mode-0600 backup, then upgraded to 0.10.0. All three existing rows survived with private default flags and empty catalog names. Restart re-applied the migration safely.
- Verified actual authenticated Owner listing/unlisting, cross-owner denial, CSRF refusal, non-ready and malformed-origin denial, invalid title refusal, audit evidence, immediate expiry/access-disable visibility removal, and recovery. Public responses exposed only slug, display name and exact origin. Thirty additional fictional listings exercised the 24 + 7 page boundary and invalid query/cursor refusal.
- The independent Website reached Account over a temporary private TLS gateway. Account app outage produced a 503 directory response with no stale listings while Website home, pricing and checkout stayed available. Public Profile and Tournament links reached their unchanged local candidate applications.
- Both pre- and post-upgrade protected backups restored successfully. The pre-upgrade restore retained three installations and no catalog column; the post-upgrade restore retained 34 installations, 33 opted-in flags (two invalid/ineligible rows were excluded from public results), both catalog columns and three Owner listing audits.
- The local integrated 100-request test at concurrency eight completed 100/100, median 17 ms, p95 47 ms, maximum 51 ms. This is fictional local observation, not shared-droplet capacity certification.
- Account and Website Owner settings and navigation passed desktop 1440x900, mobile portrait 390x844 and landscape 844x390 keyboard, overflow and script checks.

Final local Account image manifest: sha256:00011b495d593689d9530ec2f65181be5db96eb440f740ae363d1c467a21bdf3.

## 0.11.0 PostgreSQL role separation

The standalone deployment now uses the original product-local bootstrap database identity only in a protected one-shot role provisioner. It transfers existing known schemas and objects to the non-superuser migration owner, then the one-shot exact application image applies idempotent schema and grants. The normal app uses an independent non-owner, non-superuser runtime role and refuses incorrect roles, DDL-capable access or a missing release marker before hosting requests. Development retains its local bootstrap workflow. The dedicated migration connection file never enters the normal app.

The new pr_deployment.schema_contract table is migration-owned and runtime-readable only. Existing domain rows, IDs, privacy receipts and audit evidence are preserved. Runtime receives bounded product-specific write permissions, sequence usage and no DDL or truncate permission. Grant changes are repeated from the exact source on migration; direct operator-only functions remain inaccessible. Prepare protected backups and quiesce the app before any upgrade or rollback.

### Local acceptance

- Release tests 74/74; dependency advisory scan found no known vulnerable NuGet packages from configured sources. Production Compose validation and independent image build passed.
- Three predecessor products started with their original product-local database owner. Actual fictional Account signup and ready listing, Owner-created Tournament event, and Profile identity handoff/session were present before the protected upgrade. Each mode-0600 pre-migration dump restored separately. Explicit ownership transfer and role/migration one-shot services completed before opening the restricted app.
- Normal runtime identities denied CREATE SCHEMA, CREATE TEMP TABLE, ALTER, DROP, TRUNCATE, CREATE ROLE, SET ROLE migration owner and release-marker mutation. Each app refused a privileged legacy database connection. Operator privacy requeue, protected audit/receipt changes and direct catalog lifecycle edit were denied. Runtime cannot CONNECT to maintenance or separately restored databases.
- Verified actual Account signup and listing update, verified Owner session and Tournament event/competition/table/visibility/lifecycle updates, free-player phone registration, Profile session reuse, signed privacy erasure, two receiver acknowledgements and retained anonymous tournament history with the new roles. No fictional contact data was sent externally. Restored post-change dumps matched representative pre/post inventories and the release marker; migrations and roles reapplied idempotently.
- Four-product responsive checks passed 1440x900, 390x844 and 844x390. Local capped catalog test (60 requests, concurrency six) passed all responses: at the 192/160 MiB app/DB caps median 99 ms, p95 202 ms, max 655 ms; at smaller 160/128 MiB caps median 101 ms, p95 693 ms, max 885 ms. The second profile is the proposed shared-droplet reserve profile. Results are fictional local observations.
- Existing PostgreSQL maintenance databases are default-deny for runtime. Any later separately restored database in the same isolated cluster must revoke runtime/public CONNECT before the normal service starts. Recovery stacks remain private and applicable durable privacy directives must be replayed before reopening.

Final candidate local image manifest sha256:4c0908cb186c9e6da12676953c676a9482d244953be1da090afd43c2661c74e6.

### Private remote Sandbox certification (2026-12-22/23)

The four-product private Sandbox used this exact runtime candidate (aec6023) and the independent Website candidate, separate product PostgreSQL volumes, dedicated internal app ingress, exact temporary TLS and a separate loopback-only proxy. All role preparation/migration one-shot exits were zero after correcting the TCP readiness race. Fresh protected application/database credentials were separated. Account signup/catalog, first Organizer handoff, event/competition/table/lifecycle changes, Profile identity handoff, mobile player registration, signed privacy erasure and both receiver receipts passed. Public internal-path requests returned 404. Runtime identities were denied schema/role/marker/truncate operations and alternate maintenance/recovery database access.

Remote preflight had 2,448 MiB available with a 2,288 MiB admission threshold; minimum sampled headroom during the private rehearsal was 2,023 MiB. The four app limits were 160 MiB, the three database limits 128 MiB and the proxy 80 MiB (1,104 MiB total steady-state limit). The 60-request remote loopback directory load at concurrency six completed all responses (291 ms median, 1,397 ms p95, 1,596 ms max). A separate tunneled browser-client load completed 60/60 (327 ms median, 545 ms p95, 1,279 ms maximum). These are separate fictional workloads under intentionally constrained CPU quotas. The initial cold catalog request and first Organizer connection failed closed and worked after warm-up; validate both routes and capacity under the final public resource envelope before accepting real users.

Three actual mode-0600 post-migration remote backups restored with matching representative inventories and read-only release marker. Runtime could not connect to the recovery DBs. Account DB outage produced failed Account readiness and an explicit unavailable directory while the independent Website home/pricing, Tournament and Profile readiness remained available; restart recovered the catalog. Actual browser layout and keyboard checks covered 1440x900, 390x844 and 844x390. Representative mobile Lighthouse on Website directory, Account login, Profile directory and Tournament public home scored 100 in Performance, Accessibility, Best Practices and SEO. A Website label-in-name defect was corrected and re-audited.

All temporary local and remote volumes, containers, networks, credential/dump directories, private proxy and temporary remote image references were removed. After cleanup the shared host had 2,433 MiB available, the seven existing League containers were up, and the private path and listener were absent. This is evidence for the private certification only; public DNS, shared ingress, persistent Production keys, real email, live payments and public promotion require separate approval.

## 0.12.0 Automated billing and dry-run provisioning

Account owns the verified-email Tournament subscription workflow, server-side $5.99 USD monthly introductory price, first-invoice percentage coupon reservations, protected provider references, signed test webhooks, independent per-installation paid periods, billing history, customer cancellation and audited Admin full invoice refunds. The deterministic provider and the Stripe test adapter are independently gated by configuration. The Website retains its no-charge preview and links to authenticated Account billing. New paid access is based on a verified provider snapshot and an atomic transaction; browser redirects never grant access.

New purchases establish a billing-managed installation and append lifecycle history through a narrow migration-owned routine. Existing beta/manual entitlements remain intact. Purchase entitlements aggregate valid paid installations; each paid installation additionally checks its own paid term and payment state. Expiry, cancellation or refund withdraws exact installation access and schedules retention; a legal hold prevents deletion eligibility. The worker validates a durable provisioning plan with the reserved DNS label and isolated resource requirements. Its completed dry-run creates no public origin, credentials, infrastructure, or ready state. Actual isolated resource/DNS execution and live provider activation remain separate approved phases.

The Stripe adapter pins 2024-10-28.acacia, verifies the exact configured test Price (599 cents USD, one month), uses the hosted Checkout/API with server-owned metadata and idempotency, and authenticates raw webhook bytes with a five-minute timestamp window. Raw provider references are encrypted with a separate Account key and never appear in Account sources, audit or own URLs. Failed, disputed or externally refunded payments surface in the Admin status inventory. Stripe-hosted checkout/portal links necessarily use the provider's own HTTPS destinations. Real Stripe test account access was not requested or activated; mocked provider API responses and isolated fictional payments are the approved test surface.

### Local acceptance (2026-12-23/24)

- Release tests 90/90, including 16 billing cases. Dependency advisory scan found no known vulnerable NuGet packages from configured sources. The Production Compose manifest and image build passed.
- The isolated PostgreSQL 16 predecessor upgrade preserved three fictional verified accounts and an existing manually entitled listed installation. The restricted runtime refused direct installation lifecycle and mapping changes, event deletion, truncation, DDL and release-marker mutation. The guarded transition routine refused an unmanaged installation. Mode-0600 pre/post backups restored into separate databases with runtime CONNECT denied. The restored final inventory matched six orders, five invoices, seven recorded events, one refund, five managed installations, five provisioning jobs, three people and six installation rows. Repeating the exact migration preserved that inventory.
- Integrated fictional checkout verified a 25% first-invoice coupon ($4.49), concurrent single-capacity coupon reservation and replay-safe concurrent payment confirmation, encrypted references, owner restriction and valid-CSRF non-admin denial, exact installation name reservation, independent subscription expiry, full audited $5.99 refund, cancellation, 61-day retention, and legal-hold protection. A new paid installation remained eligible even with a separate expired manual grant. A second active purchase could not preserve the expired or cancelled installation's public visibility. Dry-run provisioning never created ready public infrastructure.
- Website-to-Account checkout, keyboard controls and Admin/refund pages passed at 1440x900, 390x844 and 844x390. Final Lighthouse reported 100 Performance, Accessibility and Best Practices on subscriptions and Admin; private pages scored 60 SEO because they disallow indexing. The independent Website checkout scored 100 across all four categories. The 60-request bounded fictional catalog load passed every response (10 ms median, 25 ms p95, 32 ms maximum). These local observations do not establish actual Production capacity.
- Account database outage returned readiness 503 and Website catalog 503 while Website pricing and checkout remained available. Database restart recovered readiness, catalog and authenticated billing. Final local Account image ID: `sha256:78da94a83680f1122ec4ccd31e4db4996a600ab1a3075418e9363d8d4f36eb2a`.

The approved phase supports full invoice refunds, provider-hosted subscription management and a durable validated provisioning plan. Actual Stripe test-account acceptance, actual isolated provisioning execution, remote certification of these changed products, operational monitoring, live email/payment activation, DNS and Production promotion remain pending.

## 0.12.1 .NET 10 LTS runtime upgrade

- Release tests 90/90 passed on SDK 10.0.405. NuGet audit found no known vulnerable packages from configured sources. Both Compose manifests and the exact official Linux image build were validated. Final ASP.NET Core and .NET runtimes: 10.0.16; non-root UID 1654.
- Replaced obsolete proxy-network and password-protected PKCS#12 loading APIs. The isolated public proxy accepted valid TLS requests; an untrusted peer supplying spoofed HTTPS forwarding received a 307 redirect. Public internal-path requests were refused, and authenticated mutation with missing CSRF was rejected.
- Applied the existing migration entrypoint to advance the migration-owned release marker from 0.12.0 to 0.12.1. No data model or grant changes. Protected mode-0600 pre/post dumps restored to separate runtime-denied databases with matching representative record inventories. The predecessor image and marker rollback then forward migration passed in the fictional fixture.
- Verified Account signup and test purchase remained present. An existing authenticated Account cookie reached billing after migration.
- All four products passed 1440x900, 390x844 and 844x390 browser workflow checks. The bounded fictional Website catalog read test completed 60/60 at concurrency six (12.7 ms median, 28.1 ms p95, 29.6 ms maximum). Account database outage returned readiness/catalog 503 while independent Website pricing, Profile and Tournament remained available; restarting the database restored catalog access.
- Final local image ID: `sha256:843cc2028bfc6275fc4efd4d168a35750eeeec8a8fd7cdc63dfc130fb9ab6284`. This upgrade has local Production-mode acceptance only. Actual remote certification and public promotion require approval of the changed candidate.

A new .NET 10 account-authenticated fictional test checkout and cancellation passed. Account login mobile Lighthouse scored 100 in all four standard categories. See the Platform readiness roadmap for the consolidated current audit evidence.

## 0.13.0 isolated Tournament host execution

The approved fixture mode combines signed private claims and reports, durable nonce replay protection, five-minute renewable leases, bounded retry, exact paid-window gating and a separate local host executor. Billing and the Administrator page show setup status and password-confirmed retry. A private gateway checks current access before forwarding. Host execution is disabled by default and helper infrastructure remains outside Account.

- Final SDK 10 Release tests passed 101/101. NuGet audit found no known vulnerable packages from configured sources. Final Account image ID sha256:5fdcce4d66d750eba278ed5a34257a1626b7edb93d5da19498f7223568303754. The exact Tournament 0.13.1 image remains sha256:6d280275bb3b540ebeed66795b7d1f9aa73722ce7722337e0eb553a237d5ea4d.
- Local TLS fixture upgraded the 0.12.1 Account predecessor with the paid dry-run order and two verified fictional identities. The exact repeated schema migration, direct runtime lifecycle denial, mode-0600 Account pre/post backup restore, denied runtime access to recovery databases, unsigned/modified/replayed request refusal, one concurrent claim, ordered reports and expired lease denial passed.
- Verified two independent paid Owner sessions, actual event creation and separate database inventories, optional catalog publication, a cancellation race, five-attempt capacity cap, non-admin retry denial and password-confirmed audited retry completing a further installation. The paid route and catalog were withdrawn before host suspension. Retained backup checksum matched and protected restore recovered the original private event. The 61-day clock and legal-hold eligibility checks preserved resources.
- Desktop 1440x900, portrait 390x844 and landscape 844x390 verified billing, keyboard link navigation, public Tournament and Organizer views. Mobile Lighthouse Performance, Accessibility and Best Practices were 100 for Account billing and Tournament directory. SEO was 60 on the private noindex billing page and 100 on the Tournament directory.
- The corrected final image returned 503 with the database unavailable, recovered the authorized route on restart, and passed 60/60 gated local reads at concurrency six with 8.2 ms median, 18.9 ms p95 and 26.5 ms maximum.

These are local fictional results. Remote Sandbox verification, live provider activation, any physical deletion and public deployment require separately approved work.

## 0.13.1 Stripe claimable sandbox acceptance

A disposable local Production-mode Account fixture used an anonymous Stripe sandbox and a signed Stripe CLI 1.57.0 relay. The provider accepted the fixed USD 5.99 monthly test Price and a 25% one-time coupon. Stripe marked the hosted Card Checkout Session complete and paid at USD 4.49. Account accepted the signed Endive events, read the authoritative Acacia subscription snapshot, recorded the invoice and granted the current paid entitlement. The browser harness did not observe the automatic return navigation. The provider's stored return URL matched the private Account billing destination, and the authenticated billing page displayed the confirmed payment.

Additional genuine Stripe sandbox subscriptions verified the USD 5.99 undiscounted amount, independent paid entitlement, customer cancellation and an audited full USD 4.49 Admin refund. The hosted order was also refunded in Account and Stripe confirmed the cancellation. The relay refused unsigned input. It accepted Stripe's signed invoice, cancellation and refund events. No approved fictional test subscription remained active.

Release tests passed 109/109 on .NET 10. The final local image is sha256:e835d159b5497cf6485fd7efd9e4bd3632b15efe41a48b20acc50d784fe7f94f. No paid dependency or schema shape change was introduced. The test used fictional contacts and sandbox payment methods. The real business Stripe account, public activation, and live provider setup remain separate.
