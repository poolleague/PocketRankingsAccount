# Player Data Privacy

Version 0.3.0 adds an authenticated Account page for permanent player-data erasure. It keeps the Account, purchases, entitlements, and necessary security/transaction evidence active.

The request requires the current password, CSRF protection, and an explicit irreversible confirmation. Account stores no statistics; it creates a durable request, one target each for League, Tournament, and Player Profile, and an idempotent pending outbox message in the same transaction.

The UI reports processing until every product acknowledges completion. Version 0.4.0 adds a two-minute RS256 directive containing fixed issuer, purpose, exact product audience, installation key, request ID, PersonId, issue/expiry times, and a fresh token ID for each attempt. The usable token is never persisted. Version 0.9.0 implements disabled-by-default leased private delivery, signed receipt verification, durable installation targets and attempts, bounded retry/dead-letter and aggregate operations status. Exact live private destinations, key custody and the separately owned League consumer remain activation gates. No partial request may be presented as complete.

Database objects introduced in 0.3.0:

- `data.player_data_preferences`
- `data.player_data_requests`
- `data.player_data_request_targets`
- `data.privacy_outbox`
- `ux_active_player_data_request`
- `fk_player_data_preferences_request`

The destructive product actions have no data rollback. Code rollback must preserve queued directives and the opted-out preference. Restored backups must replay completed deletion directives before serving traffic.

## Operator recovery and alerting (0.9.0)

The private GET /internal/privacy/status returns only aggregate pending, in-flight, completed, attention, awaiting configuration and League pending counts. Monitor it at the approved private gateway; 503 means intervention is required. The worker claims one target at a time with a 45-second lease, drains at most eight per cycle, and retries transient failures with exponential delays from five seconds. At eight attempts, or on a nonretryable invalid receipt, the target moves to needs_attention. Expired workers cannot finalize a new lease. The Account customer status stays pending or needs attention until every required target verifies a receipt.

After remediating a route or receipt pin, an authorized database operator can run `SELECT data.requeue_privacy_delivery('tournament','<installation-key>','retry_after_remediation');` in the protected Account database. The function refuses an in-flight destination, retains attempt evidence and writes a bounded operator audit entry. The app exposes no public requeue route. Before serving a restored consumer, isolate its public/integration traffic, register and verify its exact private route and key, then use the same function with reason `restore_replay` for its exact product/installation. Verify all its historical targets have fresh authenticated acknowledgements before reopening. For a newly provisioned installation, register the private route and complete all historical suppression deliveries before making it publicly ready. Preserve the current Account preference/request/attempt ledger and point-in-time recovery evidence; a stale Account backup without the completed directives must not be treated as authoritative. League remains pending and must be handled by its separate owner-approved consumer.
