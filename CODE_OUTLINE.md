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
