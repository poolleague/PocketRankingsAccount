# Account Database Layout

Account owns identity, credentials, sessions, entitlements, and privacy-request orchestration only. It does not store brackets, score sheets, league operations, achievements, or player statistics.

Version 0.3.0 adds `data.player_data_preferences`, `data.player_data_requests`, `data.player_data_request_targets`, and `data.privacy_outbox`. One irreversible request creates three idempotent targets—League, Tournament, and Player Profile—in the same transaction. Only one processing request is allowed per person; a future fresh opt-in can later create a new request without rewriting the completed receipt. The outbox payload contains the Account-owned `PersonId` only because each isolated product needs it to locate and then erase or unlink its own data. Logs and public responses must never expose that payload.

Version 0.4.0 adds `data.product_installations`, `data.product_lifecycle_history`, and the append-only `data.reject_lifecycle_history_mutation()` trigger. The registry records one League or Tournament purchase installation, its opaque installation key, current lifecycle state, immediate access-disable time, exact 61-day deletion due time, legal-hold state/reason, and deletion completion. Version 0.6.0 adds the owner-controlled `public_origin` and `identity_callback_url` used only after an installation reaches `ready`; browser input never supplies a callback. Lifecycle history records every state transition and reason without storing customer operational data. The schema is orchestration evidence only; each product database, stack, credentials, storage, and backups remain isolated.

Version 0.5.0 adds Account-owned email access and delivery metadata:

- `secu.person_email_contacts` stores the primary contact and verification time. The address never crosses into another product.
- `secu.one_time_tokens` stores only 64-character keyed hashes for email verification, password recovery, and the path-scoped reset session. Purpose, expiry, consume, and revoke state make each handoff bounded and single-use.
- `secu.abuse_windows` stores purpose-separated keyed hashes for subject and request source in fixed windows; writes prune rows older than two days.
- `comm.outbound_messages` and `comm.delivery_attempts` retain template, outcome, transport, and bounded result-code metadata. They intentionally omit destination, rendered content, provider credentials/identifiers, and usable tokens.
- `comm.suppressions` prevents new delivery-token creation for a suppressed contact.

Signup creates person, credential, and primary email atomically. Verification
atomically consumes the token and marks the contact verified. Password reset
atomically consumes the reset session, replaces the password hash, increments
the security generation, revokes every active session and one-time token, and
writes an audit entry. Startup schema changes remain idempotent and preserve
existing data. `ux_person_credentials_user_name_ci` makes the username lookup
contract and database uniqueness rule agree across letter casing.

The existing `idn.entitlements` table now has an app-owned sequence for atomic
first-connect beta grants. `EnsureBetaEntitlement` inserts only when the
PersonId/product pair is absent and never rewrites a paid or manually granted
row. Identity proof issuance checks both verified primary email and a current,
unexpired entitlement.

Rollback may remove runtime code but must not delete contacts, verification
state, token/delivery evidence, opted-out preferences, requests, targets,
undelivered messages, installation records, or lifecycle evidence. A restored
database must replay completed privacy directives before accepting normal
projection traffic. Provider deletion is forward-recovery only and cannot be
represented as complete until separately implemented verification proves the
stack, database, storage, and expired backups are gone.

## 0.8.0 Organizer access

`data.product_installations.organizer_callback_url` is empty by default and binds the exact fixed HTTPS organizer callback to the installation's public origin. `data.organizer_access_keys` stores installation FK/key UUID composite PK, public RSA PEM, validity start/end and optional revocation. `idn.issued_identity_tokens` adds purpose, nullable installation_key and account_generation. Legacy rows default to product_access, which cannot authorize organizer access. The private decision joins the exact nonrevoked organizer issuance, verified primary contact, active person, credential generation, ready owned installation, valid installation key and current Tournament entitlement. Startup adds these contracts idempotently. App rollback preserves issuance/registry/revocation evidence; restore a protected verified backup only when forward recovery cannot succeed.

## 0.9.0 privacy delivery

Database additions: data.privacy_delivery_destinations (exact product/installation route, public receipt pin, enable/validity/revocation); data.privacy_delivery_targets (request/installation composite PK, pending/in_flight/completed/needs_attention, lease/fencing, attempt count, next due, receipt key/completion); data.privacy_delivery_attempts (durable attempt ID, scope FK, timing and bounded outcome/HTTP metadata). Due, lease and attempt-scope indexes, guard_privacy_delivery_attempt trigger and restricted requeue_privacy_delivery(text,text,text) function. Legacy per-product targets/outbox remain authoritative summary. Additive startup migration; preserve evidence on rollback. Never reverse a completed erasure.

## 0.10.0 public Tournament catalog

Additive `data.product_installations.catalog_listed` (false by default) and `catalog_display_name` (bounded 100-character public title, empty by default). Partial `ix_tournament_public_catalog` uses canonical ordinal slug ordering over ready, enabled opt-in Tournament rows; `ix_tournament_owner_catalog` scopes listing management to the owner. Public catalog joins verified active owner and current Tournament entitlement, returns only slug, public title and validated exact HTTPS origin; all existing installations remain private by default. Owner mutations are audited and preserve installation key, origin, roles and entitlement. Startup is idempotent. Rollback preserves listing consent fields and audit evidence; only restore a protected backup for a non-forward-recoverable migration.

## 0.11.0 database security contract

New schema pr_deployment and table pr_deployment.schema_contract (product text primary key, version text required, migrated_at timestamptz required default CURRENT_TIMESTAMP). Introduced in 0.11.0; migration role owns schema/table; application runtime receives USAGE and SELECT only. Product schemas idn, secu, comm, data and their existing relations, sequences and routines transfer to pocketrankings_migrator; existing IDs/data and prior documented constraints remain. pocketrankings_runtime receives explicit per-table and column writes described by DatabaseRoleSecurity.cs, schema usage and sequence usage, with no ownership, elevated role attributes, DDL, truncate, or operator-only function access. Bootstrap and deployment roles are scoped to the private PostgreSQL installation. No cross-product database access.

## 0.12.0 Billing schema

The migration introduces the Account-owned billing schema. All UUIDs are application-local identifiers except the existing people and installation foreign keys.

| Object | Fields and invariants |
|---|---|
| billing.coupons | id, unique keyed code_hash, masked hint, first-invoice percent_off (1–100), maximum reservations, expires_at, enabled, created_by and created_at. |
| billing.orders | id, owner_person_id, canonical slug, provider (fixture/stripe_test), bounded state, nullable coupon_id and percent_off, creation/update/last-event and paid-period timestamps, unique keyed subscription/checkout hashes and authenticated encrypted references (subscription_cipher, customer_cipher, checkout_cipher), resume_state and operational decision_code. Partial unique reserved slug index excludes expired checkout. Owner and due indexes support bounded reads and expiry. |
| billing.invoices | local id/order FK, unique keyed provider_invoice_hash, encrypted payment reference, amount/refunded minor units restricted to the introductory price, paid_at, period_end, refund state. Indexed by order/time. |
| billing.events | keyed unique event_hash, order FK, normalized kind, occurred_at and handled_at. Insert-only runtime grant and no raw webhook body. |
| billing.refunds | stable request UUID, unique invoice FK, administrator FK, amount, pending/completed/attention status and timestamps. |
| billing.provisioning_jobs | order FK/PK, queued/dry_run_complete/cancelled/attention status, attempt counter, non-secret plan JSON and update time. Partial queue index. |
| billing.managed_installations | immutable order FK/PK and unique registry installation FK. Runtime read-only. |
| billing.create_installation(uuid) | migration-owned security-definer routine with fixed pg_catalog search path, exact paid order binding, registry insert and initial append-only history. |
| billing.transition_installation(uuid,text,text,text,timestamptz) | migration-owned security-definer guarded transitions, exact immutable mapping, retention/hold conditions and append-only history. Runtime can execute these two routines only. |

The existing idn.entitlements and data.product_installations/history contracts are reused. The runtime role retains catalog-column-only UPDATE on installations, cannot directly change lifecycle fields, cannot insert mapping/history or alter schema, and receives explicit billing table DML/sequence grants. Additive migration preserves all predecessor data; release marker changes to 0.12.0. Keep protected pre-upgrade recovery evidence. A forward correction must preserve payment and refund evidence. Restoring an old database after real payments would require verified provider reconciliation before any reopening.

Version 0.12.1 preserves the existing schema and grants. The one-shot migration advances only the release marker in `pr_deployment.schema_contract`; the runtime remains read-only for this contract.

## 0.13.0 host execution

The additive migration extends billing.provisioning_jobs with execution_attempts, lease_hash, lease_until, retry_at, failure_code and backup_sha256. Existing attempts and dry-run evidence remain intact. A lease records only a one-way purpose-separated digest, expires after five minutes and is cleared on completion, cancellation or fault. An index on retry_at and order_id covers claimable job states.

billing.provisioning_nonces records a request UUID and expires_at for bounded replay prevention. An expiry index supports small cleanup batches. Runtime receives INSERT and DELETE on nonce rows and SELECT through the existing read contract. The migration-owned release marker is 0.13.0.

billing.advance_host_installation is a migration-owned function with a fixed pg_catalog search path. It locks the exact managed fixture order, lease and matching installation, checks the paid window, records ordered lifecycle steps and registers the canonical origin, callbacks and Organizer public key at ready. Runtime gets EXECUTE. Direct lifecycle, registry ownership and Organizer-key mutations remain restricted.

The 61-day eligibility and legal-hold checks still run in Account. Suspension preserves the database and backup. Physical deletion requires separate approval. Before rolling back, preserve and reconcile protected billing and installation evidence.
