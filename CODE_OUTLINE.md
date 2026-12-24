# Account code outline

- `Controllers/AccountController.cs` — signup, login, email access, recovery,
  logout, privacy and identity connect.
- `Services/AccountSecurityFoundationService.cs` — password/session lifecycle
  and Account identity-token issuance.
- `Services/AccountRepository.cs` — Account-owned PostgreSQL contracts,
  identity, contact, entitlement, privacy and installation lifecycle records.
- `Services/AccountEmailAccessService.cs` and `Services/AccountEmailDelivery.cs`
  — keyed one-time handoffs, abuse limits and fail-closed email transport.
- `Services/ProductionHostingSecurity.cs` — mounted secrets, exact proxy/host
  settings, independently encrypted persistent session keys.
- `Services/AccountReadinessCheck.cs` — database-backed readiness.
- `docker-compose.production.yml` — standalone private deployment
  configuration; see `docs/PRODUCTION_HOSTING.md`.

- Organizer access: `Controllers/OrganizerAccessController.cs`, `Services/OrganizerAccessContract.cs`, `AccountSecurityFoundationService.IssueOrganizerIdentityToken`, and `AccountRepository.FindOrganizerConnectTarget` / `FindOrganizerDecisionKeyAsync`.

- Privacy delivery: `Services/PrivacyDeliveryStore.cs`, `PrivacyDeliveryWorker.cs`, `PrivacyDeliverySecurity.cs`, `Controllers/PrivacyDeliveryStatusController.cs`, `Services/PrivacyDirectiveSigner.cs`.

- Tournament discovery and owner opt-in: `Controllers/TournamentCatalogController.cs`, `Services/TournamentCatalogStore.cs`, `TournamentCatalogOptions.cs`, `Models/TournamentCatalogModels.cs` and `Views/TournamentCatalog/`.

Production database separation: Services/DatabaseRoleSecurity.cs verifies the migration and runtime identities, applies exact grants and publishes the migration-owned schema contract. deployment/postgres/roles.sql and bootstrap.sh run only in the protected one-shot role provisioner; the normal app verifies the contract without startup DDL.

Billing implementation: Models/BillingModels.cs, Services/BillingSecurity.cs (test-only options and reference protection), BillingPaymentProvider.cs (fixture and Stripe), BillingSchema.cs (migration and guarded registry), BillingStore.cs / BillingFulfillment.cs / BillingAdministration.cs (transactions and queue), Controllers/BillingController.cs and Views/Billing/*.cshtml. Website links to Account billing while the payment and entitlement records remain individually scoped to Account.

Host provisioning uses Models/ProvisioningModels.cs, Controllers/ProvisioningController.cs, Services/ProvisioningOptions.cs, ProvisioningSchema.cs and ProvisioningStore.cs. The host executor lives in PocketRankingsPlatform/provisioning and has no Account database credentials. Billing exposes scoped customer status and audited administrator retries.
