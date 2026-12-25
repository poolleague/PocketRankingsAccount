# Account Production-mode hosting

Version 0.13.1 development candidate. Run private Sandbox certification
before any Production launch. This manifest is an operational contract; it
does not authorize DNS, live secrets, provider activation or Production changes.

## Resource boundary

Use `docker-compose.production.yml` **standalone**, with a unique Compose
project and stable installation ID. The app uses the immutable validated
image reference. PostgreSQL uses a separate pinned image, private internal
network and volume. The app has no published host port and joins only its
own private database network plus one pre-created dedicated ingress network.
The approved reverse proxy attaches to ingress at **one exact address**.
The proxy is never attached to the database network. Do not share an
ingress network with another product or installation.

A legitimate proxy sets the original HTTPS scheme and uses a configured
host allowlist. The middleware accepts one forwarded hop from only the
explicit proxy IP. Direct callers cannot assert a trusted HTTPS scheme.
No wildcard host or proxy trust, and no plaintext session cookie.
Create the ingress network with `--internal` and an approved non-overlapping
subnet; any provider/integration egress requires an explicit separate
application-only gateway. Do not give the database or application a broad
public network to work around a routing failure.

The legacy local Compose manifest binds loopback and remains for fictional
Development testing. It does not configure the production key ring. Use
the Production manifest to validate the actual deployment posture.

## File-owned configuration

Set the non-secret values in `production.env.example` through a copy
outside the source checkout. Use exact image digests for deployment.
Substitute the approved environment, hostname, ingress network and proxy IP.
Stable `DEPLOYMENT_INSTANCE_ID` is part of the ASP.NET key discriminator;
renaming it intentionally invalidates all existing protected application data.

Create these per-installation directories in an owner-approved protected
host location, outside Git. The app container runs as the unprivileged
user from the validated .NET image. Verify its actual numeric UID/GID
before provisioning ownership. Do not use world-readable or world-writable
permissions, and never put real credentials in a Compose variable, shell
history, report, issue or PR. In Linux, application configuration, certificate
directory and key ring should be mode 0700 with files mode 0600 and readable
only by their intended service; the database secret is accessible only to
its database service. The app filesystem is read-only except its key ring
and ephemeral /tmp. The certificate and configuration mounts are read-only.
Missing source paths fail Compose instead of being created automatically.

The protected one-shot role provisioner and exact migration image prepare the product-owned schema. Production startup verifies the restricted runtime role and its release marker. The normal service has no schema-owner credential.

| Relative path | Required content |
|---|---|
| `secrets/postgres/password` | Unique database-only random password, read through PostgreSQL's password-file mechanism |
| `secrets/app/ConnectionStrings__PostgresDatabase` | Connection string for `postgres`, database `pocketrankingsaccount`, username `pocketrankingsaccount`, using the corresponding isolated password |
| `secrets/app/Deployment__DataProtectionCertificatePassword` | Random password for this installation's session certificate |
| `secrets/certificates/current.pfx` | Password-protected current RSA 2048+ certificate with private key; purpose is session key encryption only |
| `data-protection/` | Writable stable directory for XML keys encrypted with that certificate |

Additional settings in `secrets/app/` use ASP.NET configuration keys with
double underscores as separators. Each filename is one setting; file content
is its value. Protected file settings take precedence over environment values.

- `Security__FoundationHashKey`: a unique base64 key containing at least 32 random bytes.
- `Security__TokenSigningPrivateKeyPem`: a persistent RSA private signing key of at least 2048 bits. The public JWKS is derived from it.
- `Account__PublicOrigin`: approved HTTPS Account origin.
- `Communications__Email__Mode`: `disabled` until the real provider, sender and outbound path receive separate activation approval. Test email stays fictional in Development.
- `Products__PlayerProfile__ConnectEnabled` and `Products__PlayerProfile__CallbackUrl`: enable only with the separately approved exact HTTPS Profile callback. Tournament callbacks belong to a ready installation registry row.

Account's currently fixed signing key ID is `account-1`. A signing-key
rotation needs coordinated consumer pin updates and a separately tested
overlap/rotation contract before a live change. Keep the existing key stable
through restarts and rollback.

The privacy suppression key must remain stable across restarts, restore, and
rollback. Changing it without an approved privacy migration would make
existing keyed suppression evidence unusable. Never rotate it casually.
A hash key change affecting sessions also requires a deliberate session
revocation plan. Do not copy keys between products, installations, or
Sandbox and Production.

## Certificate rotation and recovery

Generate separate session certificates and keep their private keys in the
approved secret store. The mounted PFX is not the Account/Tournament identity
signing key. Startup rejects missing certificates, expired current
certificates, insufficient RSA/hash keys, missing directories, plaintext XML
ring files or an unreadable existing key ring. A new ring is encrypted,
and a restart probes protect/unprotect before accepting traffic.

For a planned rotation, stage the new certificate as `current.pfx`, keep
the prior certificate with its password in the certificate directory, and
set `Deployment__DataProtectionPreviousCertificatePath` to its absolute
container path and `Deployment__DataProtectionPreviousCertificatePassword`
in app configuration. Validate decryption of existing non-revoked key files
and sessions across an app recreation. Retain necessary previous certificate
material while any retained encrypted key depends on it. ASP.NET rotates
its data-protection XML keys on its normal lifecycle; changing the certificate
does not magically re-encrypt existing files. Removal or rewrapping of old
key material requires separate verified recovery evidence and a retention
decision.

Never delete a ring to fix a failed startup. Recover the matching certificate,
key ring and stable instance ID from the approved secret recovery mechanism,
or perform an explicitly authorized session revocation. Database dumps are
separate from the protected key/certificate inventory; do not copy usable
authentication or provider secret files into ordinary database backup artifacts.

## Private Sandbox and promotion

1. Reconcile the exact Git candidate and CI checks. Record the app image
   ID/digest and PostgreSQL image before starting.
2. Verify the intended project, isolated database volume, dedicated ingress
   network, proxy address, file ownership/modes and no published host ports.
   Run `docker compose --env-file /approved/nonsecret.env -f docker-compose.production.yml config --quiet`.
3. Run the protected database-roles and database-migrate services to completion, then verify the readiness endpoint through
   the trusted HTTPS proxy, then restart/recreate only the app. Verify
   retained schema/data, keys and applicable authenticated sessions.
4. From an untrusted ingress peer, send a forged forwarded HTTPS header and
   verify a direct HTTP request cannot obtain an authenticated HTTPS response.
   Request an unlisted hostname and verify rejection. Verify the app serves
   HTTPS requests through the real configured proxy and secure cookies.
5. Stop only the disposable Sandbox database, prove web liveness remains
   available while readiness returns 503, and restore readiness on recovery.
   Record bounded public and authenticated load checks, responsive/accessibility
   evidence, security-negative results, container health and redacted logs.
6. Take a mode-0600 custom-format backup; verify inventory and restore to a
   separate disposable database, with the exact expected schema and row counts.
   A real restore after privacy requests must replay the durable deletion ledger
   before traffic is admitted.
7. Promote only the exact validated image after explicit owner approval. A
   previous compatible image and protected backup are rollback prerequisites.
   For first activation with no earlier Production image, remove the proposed
   routes on failure and keep the isolated database and encrypted key ring
   intact for diagnosis/recovery. No unrelated product restart.
8. Complete hostname/TLS, real email/provider activation, administrator access,
   monitoring/alerting, privacy/recovery, capacity and business launch gates.
   Record release evidence. Tags and public releases require separate approval.

The approved shared proxy may host different product routes, but coordinating
that proxy and public DNS is outside this hardening candidate. A private
Sandbox can use an independent proxy with fictional certificates and no real
email or payment delivery. The live health endpoints return bounded status
and never include database or connection details. Proxy access log rules must
omit/redact query strings and authorization/cookie headers, especially email
handoffs and callback correlation state.

## Tournament Organizer access

Disabled by default. Enable via `OrganizerAccess__Enabled` only after the approved registry and private route exist. `OrganizerAccess__PrivateHost` is the exact private TLS gateway hostname in AllowedHosts. Public ingress returns 404 for /internal/*; a private app-only gateway routes exclusively /internal/organizer-access/check to Account, with HTTPS forwarding from the trusted proxy and no published private listener. Register the exact ready owned installation, verified person, current Tournament entitlement, public origin, separate /organizer-access/complete callback and installation RSA public check key validity range. Rotate by registering the replacement public key before switching the installation signer, then revoke the old key. No installation private key is stored in Account. Each signed check is read-only and queries current state even if a request is duplicated in its short signed window. Cancellation, key/proof revocation, expired entitlement and credential-generation changes deny immediately. Use HTTPS sibling browser origins for the host-only state cookie. No live provider, DNS or secret activation is included.

## 0.9.0 privacy delivery

Set PrivacyDelivery__Enabled=true only after private gateway approval; PrivacyDelivery__ProfileInstallationKey, PrivacyDelivery__AllowedPrivateHosts (semicolon-delimited exact private HTTPS hosts), PrivacyDelivery__StatusHost (distinct from Account public host, included in AllowedHosts). Register each exact /internal/privacy/player-data-erasure destination and public receipt RSA key ID/PEM with validity window. Tournament targets derive from all retained installation rows and the shared Profile from its stable configured key. No public ingress for /internal/*, no automatic destination discovery or redirects. Private /internal/privacy/status returns aggregate counts and 503 on attention or missing configuration; alert on that response and bounded worker warnings. Configure consumers and replay suppression before making a restored stack accessible.

## 0.10.0 Tournament catalog

Disabled by default. `TournamentCatalog__Enabled`, `TournamentCatalog__PublicDomain` (approved Tournament DNS suffix), `TournamentCatalog__PublicPort` (443 in Production) control publication. The public GET /public/tournament-catalog supports bounded search and keyset pagination and exposes consented display name, slug and exact canonical HTTPS origin only. Caller cannot supply a callback or link origin. The owner changes title/visibility at /Account/Tournaments after authentication; listing requires current verified identity, entitled and ready installation, with exact canonical route. Disabled, unlisted or canceled installations are excluded immediately on live reads. Website calls the owned fixed endpoint over the approved app-only HTTPS gateway with no Account database credentials. New installations default unlisted.

## 0.11.0 database role separation

Use the independent production manifest. The long-running app mounts only secrets/app and its session certificate/ring. The original product-local PostgreSQL bootstrap administrator remains the isolated DB administrator and is never supplied to the app. The one-shot database-roles service mounts secrets/postgres/password, migrator-password and runtime-password read-only; the separate database-migrate service mounts secrets/migration/connection only. Set the app connection file ConnectionStrings__PostgresDatabase to the pocketrankings_runtime login, and migration/connection to pocketrankings_migrator on this same product's PostgreSQL hostname/database. Distinct high-entropy passwords, protected 0700 owner directories/0600 readable-only files and app UID ownership are required; do not pass secrets as process arguments. The provisioning script transfers only explicitly known product schemas and rejects unexpected owners and elevated role memberships. It revokes public database CONNECT/TEMP and schema creation, granting the runtime only its own CONNECT.

Before upgrade stop the product app and protect a mode-0600 pre-change dump and named previous image. Run the reviewed database-roles and database-migrate services to completion before the app starts. Idempotent reruns reapply exact ACLs and stamp the release marker. Validate database, role grants, restored state and application readiness before reopening. For failed migration keep the application closed; recover forward by rerunning the exact reviewed migration. If rollback to a release that requires startup DDL is necessary, restore the protected pre-upgrade database into a separate product-owned recovery stack with its original bootstrap role; do not give the new runtime schema-owner privileges or expose a partially upgraded stack. Restore and replay applicable durable privacy directives before reopening.

Current grant verification additionally rejects alternate session roles, schema ownership/creation anywhere in the product database, and CONNECT to other databases in its dedicated PostgreSQL cluster. The bootstrap script revokes public/runtime CONNECT and TEMP on the default postgres and template1 maintenance databases. A recovery database is operator-private and must revoke runtime/public CONNECT before the normal app starts.

The private Sandbox launch exposed a PostgreSQL initialization timing race: the default socket-only health probe can succeed before the private TCP listener starts. The Production manifest now checks TCP loopback readiness and the protected role provisioner has a bounded private TCP readiness wait. Keep non-secret bootstrap scripts readable by their constrained helper (directory 0755, script/SQL 0644 inside the owner-protected deployment path). Bootstrap credentials remain 0600 and product-local.

## 0.12.0 Billing test configuration

Billing__Mode defaults to disabled. Test mode accepts fixture or stripe_test only on explicitly isolated example.test HTTPS origins (Development loopback is also allowed). Billing__TournamentDomain must be an exact example.test suffix. Configure Billing__ReferenceKey as a protected independent 32-byte base64 key and Billing__AdminPersonIds as explicit semicolon-delimited verified Account GUIDs. Production-mode isolated test secrets use the existing read-only Account mount. No real cards, contact records, Stripe identifiers, signing secrets or token payloads are printed or stored unencrypted.

Stripe test activation additionally requires Billing__StripeTestKey (sk_test_ or rk_test_ only), Billing__StripeTestPriceId (configured 599-cent USD monthly recurring Price) and Billing__StripeWebhookSecret. The adapter pins the provider API version 2024-10-28.acacia. A matching approved test webhook endpoint uses /billing/webhook and events checkout.session.completed/expired, invoice.paid/payment_failed, customer.subscription.updated/deleted, charge.refunded and charge.dispute.created. No live credentials are accepted by this candidate. Review provider settings and verify actual provider responses before a separate activation. Reference key retention/rotation requires protected recovery; loss fails closed.

The dry-run queue stores immutable installation scope and expected host/project, without executing container, cloud, DNS or secret operations. Promotion of the billing image and provisioning executor remains owner-gated. A paid period alone cannot make an installation ready. Verify backup, guards, current payment, exact route/registry, independent database and full release approval before exposing it.

## .NET 10 LTS upgrade

Use the official .NET 10 SDK and ASP.NET Core Linux images (Ubuntu-based defaults). The separately pinned product image retains non-root hosting and the existing session key ring/certificate contract. Version-lock the release image and keep the supported .NET 10 servicing patch current. The upgrade adds no service or paid dependency. Preserve existing keys and protected recovery evidence before changing application images. On an upgrade, stop the normal app and run the exact 0.12.1 migration entrypoint with the existing migration credential before recreating the app. For an approved rollback of this runtime-only change, quiesce the app, retain a protected backup and rerun the previous 0.12.0 image's migration entrypoint before opening the previous app. The marker changes; the schema does not.

## 0.13.0 isolated host provisioning

The default runtime retains the prior dry-run behavior. Host execution requires Billing fixture mode, Provisioning__Enabled=true, a fixed Provisioning__ImageId, Provisioning__PrivateHost matching the private Organizer host, and Provisioning__PublicPort matching the fixture catalog. Store independent 32-byte base64 Provisioning__ExecutorKey and Provisioning__RouteKey values in the protected Account mount. Give the executor key only to the host runner and the route key only to the dedicated fixture gateway. Account has no Docker access.

Public ingress refuses /internal/*. The dedicated loopback gateway admits only private claim/report requests and the existing Organizer decision. It checks route access over the restricted Account network using the private Host and separate route credential. An unavailable gate fails closed. Never log signed headers, lease bodies, credentials or provider references.

Use the separate Platform provisioning runbook for capacity checks, immutable template and image selection, per-installation keys, backup, retry and rollback. Before any approved deployment change, take a protected backup and verify recovery. Old images cannot consume host execution states without a reconciled predecessor restore or forward fix. Public routing, cloud allocation, live providers and production promotion remain separately gated.

## 0.13.1 claimable Stripe sandbox

Place the temporary sandbox test secret in the protected Billing__StripeTestKey file. The accepted prefixes are sk_test_, rk_test_ and rkcs_test_. Use an isolated Account on the existing test-only origin. The $5.99 monthly test Price and the webhook signing secret remain separate protected settings. Never print temporary credentials, claim links, signed webhook payloads or hosted session references in logs or review evidence.

Set Billing__StripeWebhookApiVersion to the exact Stripe event version for the approved relay. Supported versions are 2024-10-28.acacia (default) and 2026-12-16.endive (observed on Stripe's temporary sandbox). Stripe's signed local relay can deliver test callbacks through a loopback ingress. Outbound subscription, invoice, charge and refund API calls retain the pinned 2024-10-28.acacia shape. Event metadata and the browser redirect alone cannot grant access.

Keep live billing and Production provider setup subject to separate approval. This version updates the deployment marker and keeps the same database schema. A previous compatible image requires the corresponding marker through the existing isolated migration entrypoint.
