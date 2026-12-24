using System.Data;
using Npgsql;
using PocketRankingsAccount.Models;

namespace PocketRankingsAccount.Services;

// PostgreSQL persistence for Account's identity/entitlement models, matching
// the shape and conventions of PoolLeagueWeb/Services/LeagueRepository.cs:
// schema-per-domain, idempotent CREATE SCHEMA/TABLE IF NOT EXISTS DDL run at
// migration time (or Development startup), parameterized queries via shared Read*/Add helpers, and a
// whole-state Get()/Save() cycle.
//
// Deliberately different from LeagueRepository in one way: there is no JSON
// fallback here. LeagueRepository supports a Storage:Provider toggle so it
// can run without PostgreSQL for local dev; Account does not (yet) --
// ConnectionStrings:PostgresDatabase is required, and the constructor
// throws if it is missing. Adding a JSON fallback later, if wanted, is a
// separate, explicitly-flagged decision, not silently included here.
public class AccountRepository : IPlayerDataPrivacyStore, IAccountEmailAccessStore, IProductInstallationConnectStore
{
    private readonly string _postgresConnectionString;
    private readonly string? _profilePrivacyInstallationKey;

    public AccountRepository(IConfiguration configuration, bool initializeDevelopmentSchema)
    {
        var connectionString = configuration.GetConnectionString("PostgresDatabase");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "ConnectionStrings:PostgresDatabase is required. AccountRepository has no JSON fallback.");
        }

        _postgresConnectionString = connectionString;
        var profileKey = configuration["PrivacyDelivery:ProfileInstallationKey"];
        _profilePrivacyInstallationKey = PrivacyDeliveryOptions.ValidInstallation(profileKey) ? profileKey : null;
        if (initializeDevelopmentSchema) EnsurePostgresStore();
    }

    // Use the original schema source from the isolated migration command without constructing runtime services.
    internal static Task ApplyMigrationAsync(string connectionString)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?> { ["ConnectionStrings:PostgresDatabase"] = connectionString }).Build();
        _ = new AccountRepository(config, initializeDevelopmentSchema: true);
        return Task.CompletedTask;
    }

    // Schema-per-domain, matching PLATFORM_AGENTS.md Section 6 (coding
    // consistency) and reusing PoolLeagueWeb's own schema names where the
    // domain concept is genuinely the same:
    //   idn  -- identity/entitlement core: people, entitlements, issued
    //           identity tokens. New here -- League has no equivalent,
    //           since generic cross-product identity is what Account exists
    //           to own.
    //   secu -- security/credentials: person_credentials, person_sessions.
    //           Reuses League's exact "secu" name; same domain concept.
    //   data -- durable data: audit_log. Reuses League's exact "data" name
    //           and exact table name (data.audit_log).
    private void EnsurePostgresStore()
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();

        using var command = connection.CreateCommand();
        command.CommandText = @"
            CREATE SCHEMA IF NOT EXISTS idn;
            CREATE SCHEMA IF NOT EXISTS secu;
            CREATE SCHEMA IF NOT EXISTS data;
            CREATE SCHEMA IF NOT EXISTS comm;

            -- Id-allocation sequences for the app-assigned-PK tables below.
            -- These are standalone sequences, NOT ""GENERATED AS IDENTITY""
            -- on the column itself -- that was tried in an earlier version
            -- of this file and was a real bug (see AGENTS.md/commit
            -- history): an explicit NULL does not trigger identity
            -- generation, only an omitted column or the DEFAULT keyword
            -- does, and the whole-list Save() upsert path always passes an
            -- explicit id. A standalone sequence gives atomic, race-free id
            -- allocation for the new single-row Create* methods below
            -- without touching that already-working upsert path at all.
            CREATE SEQUENCE IF NOT EXISTS idn.people_id_seq;
            CREATE SEQUENCE IF NOT EXISTS secu.person_credentials_id_seq;
            CREATE SEQUENCE IF NOT EXISTS secu.person_sessions_id_seq;
            CREATE SEQUENCE IF NOT EXISTS secu.person_email_contacts_id_seq;
            CREATE SEQUENCE IF NOT EXISTS idn.entitlements_id_seq;

            -- Plain integer PK, not GENERATED AS IDENTITY -- matching
            -- League's secu.login_accounts. Callers must assign a unique,
            -- non-zero Id before adding a new Person to AccountState and
            -- calling Save(); Repository does not allocate ids itself.
            CREATE TABLE IF NOT EXISTS idn.people
            (
                id integer PRIMARY KEY,
                person_id uuid NOT NULL UNIQUE,
                display_name text NOT NULL,
                is_active boolean NOT NULL DEFAULT true,
                created_at timestamp with time zone NOT NULL DEFAULT NOW()
            );

            -- Same app-assigned-id contract as idn.people above.
            CREATE TABLE IF NOT EXISTS secu.person_credentials
            (
                id integer PRIMARY KEY,
                person_record_id integer NOT NULL REFERENCES idn.people(id) ON DELETE CASCADE,
                user_name text NOT NULL UNIQUE,
                password_hash text NOT NULL,
                must_change_password boolean NOT NULL DEFAULT false,
                failed_login_count integer NOT NULL DEFAULT 0,
                lockout_until timestamp with time zone NULL,
                last_password_changed_at timestamp with time zone NULL,
                security_generation bigint NOT NULL DEFAULT 1 CHECK (security_generation >= 1)
            );
            CREATE UNIQUE INDEX IF NOT EXISTS ux_person_credentials_user_name_ci
                ON secu.person_credentials(lower(user_name));

            -- session_token holds a keyed hash, never the raw cookie value,
            -- matching the principle behind League's
            -- secu.account_sessions.session_hash (see POSTGRES_SCHEMA_LAYOUT.md).
            -- Unlike League, this table keeps a surrogate integer id rather
            -- than making the hash itself the primary key; the CHECK below
            -- still enforces the same ""always a 64-char hash, never a raw
            -- token"" property. Worth aligning to hash-as-PK in a future
            -- models pass if byte-for-byte parity with League matters more
            -- than the current model shape.
            -- Same app-assigned-id contract as idn.people above.
            -- security_generation is bound to
            -- secu.person_credentials.security_generation at creation time;
            -- a session is only valid while the two still match, matching
            -- how PoolLeagueWeb ties account_sessions.security_generation
            -- to login_accounts.security_generation. This does NOT enforce
            -- single-active-session -- see the comment on the
            -- PersonSession model for why Account deliberately differs
            -- from League there.
            CREATE TABLE IF NOT EXISTS secu.person_sessions
            (
                id integer PRIMARY KEY,
                person_record_id integer NOT NULL REFERENCES idn.people(id) ON DELETE CASCADE,
                session_token text NOT NULL UNIQUE CHECK (length(session_token) = 64),
                created_at timestamp with time zone NOT NULL DEFAULT NOW(),
                last_activity_at timestamp with time zone NOT NULL DEFAULT NOW(),
                revoked_at timestamp with time zone NULL,
                security_generation bigint NOT NULL DEFAULT 1 CHECK (security_generation >= 1),
                CHECK (revoked_at IS NULL OR revoked_at >= created_at)
            );

            -- Account owns contact data; no email value or verification state is copied to another product.
            CREATE TABLE IF NOT EXISTS secu.person_email_contacts
            (
                id integer PRIMARY KEY,
                person_record_id integer NOT NULL REFERENCES idn.people(id) ON DELETE CASCADE,
                email_address text NOT NULL CHECK (length(email_address) BETWEEN 3 AND 320),
                normalized_email text NOT NULL UNIQUE CHECK (length(normalized_email) BETWEEN 3 AND 320),
                is_primary boolean NOT NULL DEFAULT true,
                verified_at timestamp with time zone NULL,
                created_at timestamp with time zone NOT NULL DEFAULT NOW(),
                updated_at timestamp with time zone NOT NULL DEFAULT NOW()
            );
            CREATE UNIQUE INDEX IF NOT EXISTS ux_person_email_contacts_primary
                ON secu.person_email_contacts(person_record_id) WHERE is_primary;

            -- Only a keyed hash is retained. Raw handoff values exist in memory only long enough to render one email.
            CREATE TABLE IF NOT EXISTS secu.one_time_tokens
            (
                token_id uuid PRIMARY KEY,
                person_record_id integer NOT NULL REFERENCES idn.people(id) ON DELETE CASCADE,
                contact_id integer NULL REFERENCES secu.person_email_contacts(id) ON DELETE CASCADE,
                purpose text NOT NULL CHECK (purpose IN ('verify_email','password_recovery','password_reset_session')),
                token_hash text NOT NULL UNIQUE CHECK (length(token_hash) = 64),
                created_at timestamp with time zone NOT NULL,
                expires_at timestamp with time zone NOT NULL,
                consumed_at timestamp with time zone NULL,
                revoked_at timestamp with time zone NULL,
                CHECK (expires_at > created_at),
                CHECK (consumed_at IS NULL OR consumed_at >= created_at),
                CHECK (revoked_at IS NULL OR revoked_at >= created_at)
            );
            CREATE INDEX IF NOT EXISTS ix_one_time_tokens_person_purpose
                ON secu.one_time_tokens(person_record_id, purpose, created_at DESC);

            -- Delivery rows intentionally omit destinations, rendered content, credentials, and usable tokens.
            CREATE TABLE IF NOT EXISTS comm.outbound_messages
            (
                message_id uuid PRIMARY KEY,
                person_record_id integer NOT NULL REFERENCES idn.people(id) ON DELETE RESTRICT,
                contact_id integer NOT NULL REFERENCES secu.person_email_contacts(id) ON DELETE RESTRICT,
                template_key text NOT NULL CHECK (template_key IN ('account_verify_email','account_password_recovery')),
                status text NOT NULL CHECK (status IN ('pending','sent','failed')),
                created_at timestamp with time zone NOT NULL,
                completed_at timestamp with time zone NULL,
                result_code text NOT NULL DEFAULT '',
                attempt_count integer NOT NULL DEFAULT 0 CHECK (attempt_count >= 0)
            );

            CREATE TABLE IF NOT EXISTS comm.delivery_attempts
            (
                attempt_id uuid PRIMARY KEY,
                message_id uuid NOT NULL REFERENCES comm.outbound_messages(message_id) ON DELETE RESTRICT,
                attempted_at timestamp with time zone NOT NULL,
                completed_at timestamp with time zone NOT NULL,
                transport_kind text NOT NULL,
                outcome text NOT NULL CHECK (outcome IN ('sent','failed')),
                result_code text NOT NULL,
                retryable boolean NOT NULL DEFAULT false,
                UNIQUE(message_id, attempt_id)
            );
            CREATE INDEX IF NOT EXISTS ix_delivery_attempts_message
                ON comm.delivery_attempts(message_id, attempted_at DESC);

            CREATE TABLE IF NOT EXISTS comm.suppressions
            (
                contact_id integer PRIMARY KEY REFERENCES secu.person_email_contacts(id) ON DELETE CASCADE,
                reason text NOT NULL,
                suppressed_at timestamp with time zone NOT NULL,
                lifted_at timestamp with time zone NULL
            );

            -- Fixed windows retain only purpose-separated keyed hashes and are pruned during writes.
            CREATE TABLE IF NOT EXISTS secu.abuse_windows
            (
                scope text NOT NULL,
                key_kind text NOT NULL CHECK (key_kind IN ('subject','source')),
                key_hash text NOT NULL CHECK (length(key_hash) = 64),
                window_started_at timestamp with time zone NOT NULL,
                request_count integer NOT NULL CHECK (request_count >= 1),
                last_seen_at timestamp with time zone NOT NULL,
                PRIMARY KEY(scope, key_kind, key_hash, window_started_at)
            );

            -- UNIQUE (person_id, product_type): one current entitlement row
            -- per person per product. This constraint is not explicitly
            -- stated in PLATFORM_AGENTS.md Section 2.2 -- it is a repository
            -- design decision inferred from ""does this PersonId have a
            -- current, unexpired entitlement row for this product"" reading
            -- most naturally as one row, updated in place, rather than a
            -- growing history. Flag it if that reading is wrong.
            -- Same app-assigned-id contract as idn.people above.
            CREATE TABLE IF NOT EXISTS idn.entitlements
            (
                id integer PRIMARY KEY,
                person_id uuid NOT NULL REFERENCES idn.people(person_id) ON DELETE CASCADE,
                product_type text NOT NULL CHECK (product_type IN ('league', 'tournament', 'player_profile', 'web')),
                tier text NOT NULL DEFAULT 'standard',
                source text NOT NULL CHECK (source IN ('beta_included', 'purchase', 'manual_grant')),
                granted_at timestamp with time zone NOT NULL DEFAULT NOW(),
                expires_at timestamp with time zone NULL,
                UNIQUE (person_id, product_type)
            );
            SELECT setval(
                'idn.entitlements_id_seq',
                GREATEST(COALESCE((SELECT MAX(id) FROM idn.entitlements), 0) + 1, 1),
                false);

            CREATE TABLE IF NOT EXISTS idn.issued_identity_tokens
            (
                token_id uuid PRIMARY KEY,
                person_id uuid NOT NULL REFERENCES idn.people(person_id) ON DELETE CASCADE,
                issued_at timestamp with time zone NOT NULL DEFAULT NOW(),
                expires_at timestamp with time zone NOT NULL,
                revoked_at timestamp with time zone NULL,
                issued_to_product_type text NOT NULL DEFAULT '',
                CHECK (expires_at > issued_at)
            );

            ALTER TABLE idn.issued_identity_tokens
                ADD COLUMN IF NOT EXISTS purpose text NOT NULL DEFAULT 'product_access',
                ADD COLUMN IF NOT EXISTS installation_key text NULL,
                ADD COLUMN IF NOT EXISTS account_generation bigint NULL;

            CREATE TABLE IF NOT EXISTS data.audit_log
            (
                id integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
                created_at timestamp with time zone NOT NULL DEFAULT NOW(),
                actor_person_id uuid NULL,
                actor_role text NOT NULL DEFAULT '',
                area text NOT NULL DEFAULT '',
                action text NOT NULL DEFAULT '',
                detail text NOT NULL DEFAULT '',
                target_type text NOT NULL DEFAULT '',
                target_id text NOT NULL DEFAULT '',
                before_json jsonb NULL,
                after_json jsonb NULL,
                reason text NOT NULL DEFAULT '',
                request_id text NOT NULL DEFAULT '',
                source text NOT NULL DEFAULT ''
            );

            CREATE TABLE IF NOT EXISTS data.player_data_preferences
            (
                person_id uuid PRIMARY KEY REFERENCES idn.people(person_id) ON DELETE CASCADE,
                is_opted_out boolean NOT NULL DEFAULT false,
                updated_at timestamp with time zone NOT NULL DEFAULT NOW(),
                current_request_id uuid NULL
            );

            CREATE TABLE IF NOT EXISTS data.player_data_requests
            (
                request_id uuid PRIMARY KEY,
                person_id uuid NOT NULL REFERENCES idn.people(person_id) ON DELETE RESTRICT,
                request_type text NOT NULL CHECK (request_type = 'permanent_player_data_erasure'),
                status text NOT NULL CHECK (status IN ('processing', 'completed', 'needs_attention')),
                requested_at timestamp with time zone NOT NULL,
                completed_at timestamp with time zone NULL,
                CHECK (completed_at IS NULL OR completed_at >= requested_at)
            );

            DROP INDEX IF EXISTS data.ux_active_player_data_request;
            CREATE UNIQUE INDEX ux_active_player_data_request
                ON data.player_data_requests(person_id)
                WHERE status = 'processing';

            CREATE TABLE IF NOT EXISTS data.player_data_request_targets
            (
                request_id uuid NOT NULL REFERENCES data.player_data_requests(request_id) ON DELETE RESTRICT,
                product_type text NOT NULL CHECK (product_type IN ('league', 'tournament', 'player_profile')),
                status text NOT NULL CHECK (status IN ('pending', 'completed', 'needs_attention')),
                completed_at timestamp with time zone NULL,
                PRIMARY KEY (request_id, product_type)
            );

            CREATE TABLE IF NOT EXISTS data.privacy_outbox
            (
                message_id uuid PRIMARY KEY,
                request_id uuid NOT NULL REFERENCES data.player_data_requests(request_id) ON DELETE RESTRICT,
                target_product text NOT NULL CHECK (target_product IN ('league', 'tournament', 'player_profile')),
                event_type text NOT NULL CHECK (event_type = 'person.player_data_erasure_requested.v1'),
                payload jsonb NOT NULL,
                delivery_status text NOT NULL DEFAULT 'pending' CHECK (delivery_status IN ('pending', 'delivered', 'needs_attention')),
                attempt_count integer NOT NULL DEFAULT 0 CHECK (attempt_count >= 0),
                created_at timestamp with time zone NOT NULL DEFAULT NOW(),
                delivered_at timestamp with time zone NULL,
                UNIQUE (request_id, target_product)
            );

            CREATE TABLE IF NOT EXISTS data.product_installations
            (
                installation_id uuid PRIMARY KEY,
                owner_person_id uuid NOT NULL REFERENCES idn.people(person_id) ON DELETE RESTRICT,
                product_type text NOT NULL CHECK (product_type IN ('league','tournament')),
                installation_key text NOT NULL CHECK (length(installation_key) BETWEEN 3 AND 160),
                lifecycle_status text NOT NULL CHECK (lifecycle_status IN ('purchase_confirmed','entitlement_recorded','provisioning_queued','infrastructure_created','migrating','validating','ready','access_disabled','retention_61_days','deletion_due','deleting','deleted','needs_attention')),
                access_disabled_at timestamp with time zone NULL,
                deletion_due_at timestamp with time zone NULL,
                deleted_at timestamp with time zone NULL,
                legal_hold_active boolean NOT NULL DEFAULT false,
                legal_hold_reason text NOT NULL DEFAULT '',
                created_at timestamp with time zone NOT NULL DEFAULT NOW(),
                updated_at timestamp with time zone NOT NULL DEFAULT NOW(),
                UNIQUE(product_type,installation_key)
            );

            ALTER TABLE data.product_installations
                ADD COLUMN IF NOT EXISTS public_origin text NOT NULL DEFAULT '',
                ADD COLUMN IF NOT EXISTS identity_callback_url text NOT NULL DEFAULT '',
                ADD COLUMN IF NOT EXISTS organizer_callback_url text NOT NULL DEFAULT '';

            -- Each private decision key belongs to one installation, with explicit expiry and revocation.
            CREATE TABLE IF NOT EXISTS data.organizer_access_keys
            (
                installation_id uuid NOT NULL REFERENCES data.product_installations(installation_id) ON DELETE RESTRICT,
                key_id uuid NOT NULL,
                public_key_pem text NOT NULL CHECK (length(public_key_pem) BETWEEN 100 AND 12000 AND position('PRIVATE KEY' in public_key_pem)=0),
                valid_from timestamptz NOT NULL,
                valid_until timestamptz NOT NULL,
                revoked_at timestamptz NULL,
                PRIMARY KEY (installation_id, key_id),
                CHECK (valid_until > valid_from)
            );

            CREATE TABLE IF NOT EXISTS data.product_lifecycle_history
            (
                lifecycle_history_id uuid PRIMARY KEY,
                installation_id uuid NOT NULL REFERENCES data.product_installations(installation_id) ON DELETE RESTRICT,
                from_status text NULL,
                to_status text NOT NULL,
                reason_code text NOT NULL,
                occurred_at timestamp with time zone NOT NULL,
                request_id uuid NOT NULL UNIQUE
            );

            CREATE OR REPLACE FUNCTION data.reject_lifecycle_history_mutation() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN RAISE EXCEPTION 'Product lifecycle history is append-only'; END; $$;
            DROP TRIGGER IF EXISTS product_lifecycle_history_append_only ON data.product_lifecycle_history;
            CREATE TRIGGER product_lifecycle_history_append_only BEFORE UPDATE OR DELETE ON data.product_lifecycle_history
            FOR EACH ROW EXECUTE FUNCTION data.reject_lifecycle_history_mutation();

            ALTER TABLE data.player_data_preferences
                DROP CONSTRAINT IF EXISTS fk_player_data_preferences_request;
            ALTER TABLE data.player_data_preferences
                ADD CONSTRAINT fk_player_data_preferences_request
                FOREIGN KEY (current_request_id) REFERENCES data.player_data_requests(request_id) ON DELETE RESTRICT;";
        command.ExecuteNonQuery();
        PrivacyDeliveryStore.EnsureSchema(connection);
        TournamentCatalogStore.EnsureSchema(connection);
        BillingStore.EnsureSchema(connection);
    }

    // Resolves only ready, enabled installations; URL validation remains at the Account security boundary.
    public ProductInstallationConnectTarget? FindReadyConnectTarget(string productType, string installationKey)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT product_type,installation_key,identity_callback_url
            FROM data.product_installations i
            WHERE product_type=@product_type AND installation_key=@installation_key
              AND lifecycle_status='ready' AND access_disabled_at IS NULL
              AND NOT EXISTS (SELECT 1 FROM billing.managed_installations bm JOIN billing.orders b ON b.id=bm.order_id WHERE bm.installation_id=i.installation_id AND (b.status<>'active' OR b.paid_until IS NULL OR b.paid_until<=CURRENT_TIMESTAMP))
              AND length(trim(identity_callback_url))>0
            """;
        command.Parameters.AddWithValue("product_type", productType);
        command.Parameters.AddWithValue("installation_key", installationKey);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new ProductInstallationConnectTarget(reader.GetString(0), reader.GetString(1), reader.GetString(2))
            : null;
    }

    // A ready installation is itself the purchase/provisioning boundary; the owner's product entitlement must also be current.
    public OrganizerConnectTarget? FindOrganizerConnectTarget(Guid personId, string installationKey, DateTime now)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand("""
            SELECT i.public_origin,i.organizer_callback_url,c.security_generation
            FROM data.product_installations i
            JOIN idn.people p ON p.person_id=i.owner_person_id AND p.is_active
            JOIN secu.person_credentials c ON c.person_record_id=p.id
            JOIN secu.person_email_contacts e ON e.person_record_id=p.id AND e.is_primary AND e.verified_at IS NOT NULL
            JOIN idn.entitlements ent ON ent.person_id=p.person_id AND ent.product_type='tournament'
            WHERE i.product_type='tournament' AND i.installation_key=@installation AND p.person_id=@person
              AND i.lifecycle_status='ready' AND i.access_disabled_at IS NULL
              AND NOT EXISTS (SELECT 1 FROM billing.managed_installations bm JOIN billing.orders b ON b.id=bm.order_id WHERE bm.installation_id=i.installation_id AND (b.status<>'active' OR b.paid_until IS NULL OR b.paid_until<=CURRENT_TIMESTAMP))
              AND ((ent.granted_at<=@now AND (ent.expires_at IS NULL OR ent.expires_at>@now))
                   OR EXISTS(SELECT 1 FROM billing.managed_installations bm JOIN billing.orders b ON b.id=bm.order_id
                       WHERE bm.installation_id=i.installation_id AND b.owner_person_id=p.person_id AND b.status='active' AND b.paid_until>@now))
              AND EXISTS (SELECT 1 FROM data.organizer_access_keys k WHERE k.installation_id=i.installation_id
                          AND k.revoked_at IS NULL AND k.valid_from<=@now AND k.valid_until>@now)
            """, connection);
        command.Parameters.AddWithValue("installation", installationKey);
        command.Parameters.AddWithValue("person", personId);
        command.Parameters.AddWithValue("now", now);
        using var reader = command.ExecuteReader();
        return reader.Read() ? new(reader.GetString(0), reader.GetString(1), reader.GetInt64(2)) : null;
    }

    // Resolve both the current installation key and entitlement decision together, including account security-generation changes.
    public async Task<string?> FindOrganizerDecisionKeyAsync(OrganizerAccessRequest request, DateTime now, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(_postgresConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            SELECT k.public_key_pem
            FROM data.product_installations i
            JOIN data.organizer_access_keys k ON k.installation_id=i.installation_id AND k.key_id=@key
            JOIN idn.people p ON p.person_id=i.owner_person_id AND p.is_active
            JOIN secu.person_credentials c ON c.person_record_id=p.id AND c.security_generation=@generation
            JOIN secu.person_email_contacts e ON e.person_record_id=p.id AND e.is_primary AND e.verified_at IS NOT NULL
            JOIN idn.entitlements ent ON ent.person_id=p.person_id AND ent.product_type='tournament'
            JOIN idn.issued_identity_tokens tok ON tok.token_id=@handoff AND tok.person_id=p.person_id
                AND tok.issued_to_product_type='tournament' AND tok.revoked_at IS NULL
                AND tok.purpose='tournament_organizer_access' AND tok.installation_key=i.installation_key
                AND tok.account_generation=c.security_generation
            WHERE i.product_type='tournament' AND i.installation_key=@installation AND p.person_id=@person
              AND i.lifecycle_status='ready' AND i.access_disabled_at IS NULL
              AND NOT EXISTS (SELECT 1 FROM billing.managed_installations bm JOIN billing.orders b ON b.id=bm.order_id WHERE bm.installation_id=i.installation_id AND (b.status<>'active' OR b.paid_until IS NULL OR b.paid_until<=CURRENT_TIMESTAMP))
              AND ((ent.granted_at<=@now AND (ent.expires_at IS NULL OR ent.expires_at>@now))
                   OR EXISTS(SELECT 1 FROM billing.managed_installations bm JOIN billing.orders b ON b.id=bm.order_id
                       WHERE bm.installation_id=i.installation_id AND b.owner_person_id=p.person_id AND b.status='active' AND b.paid_until>@now))
              AND k.revoked_at IS NULL AND k.valid_from<=@now AND k.valid_until>@now
            """, connection) { CommandTimeout = 3 };
        command.Parameters.AddWithValue("installation", request.Installation);
        command.Parameters.AddWithValue("key", request.KeyId);
        command.Parameters.AddWithValue("person", request.PersonId);
        command.Parameters.AddWithValue("generation", request.Generation);
        command.Parameters.AddWithValue("handoff", request.HandoffId);
        command.Parameters.AddWithValue("now", now);
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }

    private static void SetSchemaSearchPath(NpgsqlConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SET search_path TO idn, secu, data, public;";
        command.ExecuteNonQuery();
    }

    public AccountState Get()
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);

        return new AccountState
        {
            People = LoadPeople(connection),
            Credentials = LoadCredentials(connection),
            Sessions = LoadSessions(connection),
            Entitlements = LoadEntitlements(connection),
            IssuedTokens = LoadIssuedTokens(connection),
            AuditLog = LoadAuditLog(connection)
        };
    }

    // People, Credentials, Sessions, Entitlements, and IssuedTokens are
    // mutable entities and are upserted whole-list (ON CONFLICT DO UPDATE),
    // matching LeagueRepository.SyncAccounts. AuditLog is append-only and
    // uses a different strategy -- see SyncAuditLog below, matching
    // LeagueRepository.SyncAuditLog's IsPersisted-filtered insert-only
    // pattern exactly.
    public void Save(AccountState state)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);
        using var transaction = connection.BeginTransaction();

        SyncPeople(connection, transaction, state.People);
        SyncCredentials(connection, transaction, state.Credentials);
        SyncSessions(connection, transaction, state.Sessions);
        SyncEntitlements(connection, transaction, state.Entitlements);
        SyncIssuedTokens(connection, transaction, state.IssuedTokens);
        SyncAuditLog(connection, transaction, state.AuditLog);

        transaction.Commit();
    }

    // ---- People ----------------------------------------------------

    private static List<Person> LoadPeople(NpgsqlConnection connection)
    {
        var people = new List<Person>();
        using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT id, person_id, display_name, is_active, created_at
            FROM idn.people
            ORDER BY id;";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            people.Add(new Person
            {
                Id = ReadInt(reader, "id"),
                PersonId = ReadGuid(reader, "person_id"),
                DisplayName = ReadString(reader, "display_name"),
                IsActive = ReadBool(reader, "is_active", true),
                CreatedAt = ReadDateTime(reader, "created_at") ?? DateTime.UtcNow
            });
        }
        return people;
    }

    private static void SyncPeople(NpgsqlConnection connection, NpgsqlTransaction transaction, List<Person> people)
    {
        foreach (var person in people)
        {
            using var command = NewCommand(connection, transaction, @"
                INSERT INTO idn.people (id, person_id, display_name, is_active, created_at)
                VALUES (@id, @person_id, @display_name, @is_active, @created_at)
                ON CONFLICT (id) DO UPDATE SET
                    display_name = EXCLUDED.display_name,
                    is_active = EXCLUDED.is_active;");
            Add(command, "@id", person.Id);
            Add(command, "@person_id", person.PersonId);
            Add(command, "@display_name", person.DisplayName);
            Add(command, "@is_active", person.IsActive);
            Add(command, "@created_at", person.CreatedAt);
            command.ExecuteNonQuery();
        }
    }

    // ---- PersonCredential --------------------------------------------

    private static List<PersonCredential> LoadCredentials(NpgsqlConnection connection)
    {
        var credentials = new List<PersonCredential>();
        using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT id, person_record_id, user_name, password_hash, must_change_password,
                   failed_login_count, lockout_until, last_password_changed_at, security_generation
            FROM secu.person_credentials
            ORDER BY id;";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            credentials.Add(new PersonCredential
            {
                Id = ReadInt(reader, "id"),
                PersonRecordId = ReadInt(reader, "person_record_id"),
                UserName = ReadString(reader, "user_name"),
                PasswordHash = ReadString(reader, "password_hash"),
                MustChangePassword = ReadBool(reader, "must_change_password"),
                FailedLoginCount = ReadInt(reader, "failed_login_count"),
                LockoutUntil = ReadDateTime(reader, "lockout_until"),
                LastPasswordChangedAt = ReadDateTime(reader, "last_password_changed_at"),
                SecurityGeneration = Convert.ToInt64(reader["security_generation"])
            });
        }
        return credentials;
    }

    private static void SyncCredentials(NpgsqlConnection connection, NpgsqlTransaction transaction, List<PersonCredential> credentials)
    {
        foreach (var credential in credentials)
        {
            using var command = NewCommand(connection, transaction, @"
                INSERT INTO secu.person_credentials (
                    id, person_record_id, user_name, password_hash, must_change_password,
                    failed_login_count, lockout_until, last_password_changed_at, security_generation
                )
                VALUES (
                    @id, @person_record_id, @user_name, @password_hash, @must_change_password,
                    @failed_login_count, @lockout_until, @last_password_changed_at, @security_generation
                )
                ON CONFLICT (id) DO UPDATE SET
                    password_hash = EXCLUDED.password_hash,
                    must_change_password = EXCLUDED.must_change_password,
                    failed_login_count = EXCLUDED.failed_login_count,
                    lockout_until = EXCLUDED.lockout_until,
                    last_password_changed_at = EXCLUDED.last_password_changed_at,
                    security_generation = GREATEST(secu.person_credentials.security_generation, EXCLUDED.security_generation);");
            Add(command, "@id", credential.Id);
            Add(command, "@person_record_id", credential.PersonRecordId);
            Add(command, "@user_name", credential.UserName);
            Add(command, "@password_hash", credential.PasswordHash);
            Add(command, "@must_change_password", credential.MustChangePassword);
            Add(command, "@failed_login_count", credential.FailedLoginCount);
            Add(command, "@lockout_until", credential.LockoutUntil);
            Add(command, "@last_password_changed_at", credential.LastPasswordChangedAt);
            Add(command, "@security_generation", Math.Max(1, credential.SecurityGeneration));
            command.ExecuteNonQuery();
        }
    }

    // ---- PersonSession -------------------------------------------------

    private static List<PersonSession> LoadSessions(NpgsqlConnection connection)
    {
        var sessions = new List<PersonSession>();
        using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT id, person_record_id, session_token, created_at, last_activity_at, revoked_at, security_generation
            FROM secu.person_sessions
            ORDER BY id;";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            sessions.Add(new PersonSession
            {
                Id = ReadInt(reader, "id"),
                PersonRecordId = ReadInt(reader, "person_record_id"),
                SessionToken = ReadString(reader, "session_token"),
                CreatedAt = ReadDateTime(reader, "created_at") ?? DateTime.UtcNow,
                LastActivityAt = ReadDateTime(reader, "last_activity_at") ?? DateTime.UtcNow,
                RevokedAt = ReadDateTime(reader, "revoked_at"),
                SecurityGeneration = Convert.ToInt64(reader["security_generation"])
            });
        }
        return sessions;
    }

    private static void SyncSessions(NpgsqlConnection connection, NpgsqlTransaction transaction, List<PersonSession> sessions)
    {
        foreach (var session in sessions)
        {
            using var command = NewCommand(connection, transaction, @"
                INSERT INTO secu.person_sessions (
                    id, person_record_id, session_token, created_at, last_activity_at, revoked_at, security_generation
                )
                VALUES (
                    @id, @person_record_id, @session_token, @created_at, @last_activity_at, @revoked_at, @security_generation
                )
                ON CONFLICT (id) DO UPDATE SET
                    last_activity_at = EXCLUDED.last_activity_at,
                    revoked_at = EXCLUDED.revoked_at;");
            Add(command, "@id", session.Id);
            Add(command, "@person_record_id", session.PersonRecordId);
            Add(command, "@session_token", session.SessionToken);
            Add(command, "@created_at", session.CreatedAt);
            Add(command, "@last_activity_at", session.LastActivityAt);
            Add(command, "@revoked_at", session.RevokedAt);
            Add(command, "@security_generation", Math.Max(1, session.SecurityGeneration));
            command.ExecuteNonQuery();
        }
    }

    // ---- Entitlement -----------------------------------------------

    private static List<Entitlement> LoadEntitlements(NpgsqlConnection connection)
    {
        var entitlements = new List<Entitlement>();
        using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT id, person_id, product_type, tier, source, granted_at, expires_at
            FROM idn.entitlements
            ORDER BY id;";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            entitlements.Add(new Entitlement
            {
                Id = ReadInt(reader, "id"),
                PersonId = ReadGuid(reader, "person_id"),
                ProductType = ReadString(reader, "product_type", ProductTypes.League),
                Tier = ReadString(reader, "tier", "standard"),
                Source = ReadString(reader, "source", EntitlementSources.BetaIncluded),
                GrantedAt = ReadDateTime(reader, "granted_at") ?? DateTime.UtcNow,
                ExpiresAt = ReadDateTime(reader, "expires_at")
            });
        }
        return entitlements;
    }

    private static void SyncEntitlements(NpgsqlConnection connection, NpgsqlTransaction transaction, List<Entitlement> entitlements)
    {
        foreach (var entitlement in entitlements)
        {
            using var command = NewCommand(connection, transaction, @"
                INSERT INTO idn.entitlements (id, person_id, product_type, tier, source, granted_at, expires_at)
                VALUES (@id, @person_id, @product_type, @tier, @source, @granted_at, @expires_at)
                ON CONFLICT (id) DO UPDATE SET
                    tier = EXCLUDED.tier,
                    expires_at = EXCLUDED.expires_at;");
            Add(command, "@id", entitlement.Id);
            Add(command, "@person_id", entitlement.PersonId);
            Add(command, "@product_type", entitlement.ProductType);
            Add(command, "@tier", entitlement.Tier);
            Add(command, "@source", entitlement.Source);
            Add(command, "@granted_at", entitlement.GrantedAt);
            Add(command, "@expires_at", entitlement.ExpiresAt);
            command.ExecuteNonQuery();
        }
    }

    // Grants the reversible beta policy once per person/product without changing any paid or manually granted row.
    public void EnsureBetaEntitlement(Guid personId, string productType, DateTime now)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);
        using var transaction = connection.BeginTransaction();
        var entitlementId = (int)(long)NewCommand(connection, transaction, "SELECT nextval('idn.entitlements_id_seq');").ExecuteScalar()!;
        var inserted = false;
        using (var command = NewCommand(connection, transaction, @"
            INSERT INTO idn.entitlements(id,person_id,product_type,tier,source,granted_at,expires_at)
            VALUES(@id,@person_id,@product_type,'standard','beta_included',@now,@expires_at)
            ON CONFLICT(person_id,product_type) DO NOTHING;"))
        {
            Add(command, "@id", entitlementId);
            Add(command, "@person_id", personId);
            Add(command, "@product_type", productType);
            Add(command, "@now", now);
            Add(command, "@expires_at", BetaAccessPolicy.PlaceholderExpiresAt);
            inserted = command.ExecuteNonQuery() == 1;
        }
        if (inserted)
        {
            using var audit = NewCommand(connection, transaction, @"
                INSERT INTO data.audit_log(created_at,actor_person_id,actor_role,area,action,detail,target_type,target_id,source)
                VALUES(@now,@person_id,'person','entitlement','beta_entitlement_granted','Beta-included product access granted','entitlement',@product_type,'AccountRepository');");
            Add(audit, "@now", now);
            Add(audit, "@person_id", personId);
            Add(audit, "@product_type", productType);
            audit.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    // Keeps authorization at Account's token boundary rather than trusting a consuming product to infer access.
    public bool HasCurrentEntitlement(Guid personId, string productType, DateTime now)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);
        using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT EXISTS(
                SELECT 1 FROM idn.entitlements
                WHERE person_id=@person_id AND product_type=@product_type
                  AND (expires_at IS NULL OR expires_at>@now));";
        Add(command, "@person_id", personId);
        Add(command, "@product_type", productType);
        Add(command, "@now", now);
        return (bool)(command.ExecuteScalar() ?? false);
    }

    // ---- IssuedIdentityToken -------------------------------------------

    private static List<IssuedIdentityToken> LoadIssuedTokens(NpgsqlConnection connection)
    {
        var tokens = new List<IssuedIdentityToken>();
        using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT token_id, person_id, issued_at, expires_at, revoked_at, issued_to_product_type, purpose, installation_key, account_generation
            FROM idn.issued_identity_tokens
            ORDER BY issued_at;";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            tokens.Add(new IssuedIdentityToken
            {
                TokenId = ReadGuid(reader, "token_id"),
                PersonId = ReadGuid(reader, "person_id"),
                IssuedAt = ReadDateTime(reader, "issued_at") ?? DateTime.UtcNow,
                ExpiresAt = ReadDateTime(reader, "expires_at") ?? DateTime.UtcNow,
                RevokedAt = ReadDateTime(reader, "revoked_at"),
                IssuedToProductType = ReadString(reader, "issued_to_product_type"),
                Purpose = ReadString(reader, "purpose"),
                InstallationKey = reader.IsDBNull(reader.GetOrdinal("installation_key")) ? null : ReadString(reader, "installation_key"),
                AccountGeneration = reader.IsDBNull(reader.GetOrdinal("account_generation")) ? null : reader.GetInt64(reader.GetOrdinal("account_generation"))
            });
        }
        return tokens;
    }

    private static void SyncIssuedTokens(NpgsqlConnection connection, NpgsqlTransaction transaction, List<IssuedIdentityToken> tokens)
    {
        foreach (var token in tokens)
        {
            using var command = NewCommand(connection, transaction, @"
                INSERT INTO idn.issued_identity_tokens (
                    token_id, person_id, issued_at, expires_at, revoked_at, issued_to_product_type, purpose, installation_key, account_generation
                )
                VALUES (
                    @token_id, @person_id, @issued_at, @expires_at, @revoked_at, @issued_to_product_type, @purpose, @installation_key, @account_generation
                )
                ON CONFLICT (token_id) DO UPDATE SET
                    revoked_at = COALESCE(idn.issued_identity_tokens.revoked_at, EXCLUDED.revoked_at);");
            Add(command, "@token_id", token.TokenId);
            Add(command, "@person_id", token.PersonId);
            Add(command, "@issued_at", token.IssuedAt);
            Add(command, "@expires_at", token.ExpiresAt);
            Add(command, "@revoked_at", token.RevokedAt);
            Add(command, "@issued_to_product_type", token.IssuedToProductType);
            Add(command, "@purpose", token.Purpose);
            command.Parameters.Add("installation_key", NpgsqlTypes.NpgsqlDbType.Text).Value = (object?)token.InstallationKey ?? DBNull.Value;
            command.Parameters.Add("account_generation", NpgsqlTypes.NpgsqlDbType.Bigint).Value = (object?)token.AccountGeneration ?? DBNull.Value;
            command.ExecuteNonQuery();
        }
    }

    // ---- AccountAuditLogEntry -------------------------------------------
    //
    // Insert-only, filtered by the transient IsPersisted flag -- matching
    // LeagueRepository.SyncAuditLog exactly. Audit rows are never updated
    // once written, so there is no ON CONFLICT clause at all: a row is
    // either new (not yet in the database) or already there and untouched.

    private static List<AccountAuditLogEntry> LoadAuditLog(NpgsqlConnection connection)
    {
        var entries = new List<AccountAuditLogEntry>();
        using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT id, created_at, actor_person_id, actor_role, area, action, detail,
                   target_type, target_id, before_json, after_json, reason, request_id, source
            FROM data.audit_log
            ORDER BY created_at, id;";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            entries.Add(new AccountAuditLogEntry
            {
                IsPersisted = true,
                Id = ReadInt(reader, "id"),
                CreatedAt = ReadDateTime(reader, "created_at") ?? DateTime.UtcNow,
                ActorPersonId = reader.IsDBNull(reader.GetOrdinal("actor_person_id"))
                    ? null
                    : ReadGuid(reader, "actor_person_id"),
                ActorRole = ReadString(reader, "actor_role"),
                Area = ReadString(reader, "area"),
                Action = ReadString(reader, "action"),
                Detail = ReadString(reader, "detail"),
                TargetType = ReadString(reader, "target_type"),
                TargetId = ReadString(reader, "target_id"),
                BeforeJson = ReadString(reader, "before_json"),
                AfterJson = ReadString(reader, "after_json"),
                Reason = ReadString(reader, "reason"),
                RequestId = ReadString(reader, "request_id"),
                Source = ReadString(reader, "source")
            });
        }
        return entries;
    }

    private static void SyncAuditLog(NpgsqlConnection connection, NpgsqlTransaction transaction, List<AccountAuditLogEntry> entries)
    {
        foreach (var entry in entries.Where(entry => !entry.IsPersisted))
        {
            using var command = NewCommand(connection, transaction, @"
                INSERT INTO data.audit_log (
                    created_at, actor_person_id, actor_role, area, action, detail,
                    target_type, target_id, before_json, after_json, reason, request_id, source
                )
                VALUES (
                    @created_at, @actor_person_id, @actor_role, @area, @action, @detail,
                    @target_type, @target_id,
                    CAST(NULLIF(@before_json, '') AS jsonb),
                    CAST(NULLIF(@after_json, '') AS jsonb),
                    @reason, @request_id, @source
                )
                RETURNING id;");
            Add(command, "@created_at", entry.CreatedAt);
            Add(command, "@actor_person_id", entry.ActorPersonId);
            Add(command, "@actor_role", entry.ActorRole);
            Add(command, "@area", entry.Area);
            Add(command, "@action", entry.Action);
            Add(command, "@detail", entry.Detail);
            Add(command, "@target_type", entry.TargetType);
            Add(command, "@target_id", entry.TargetId);
            Add(command, "@before_json", entry.BeforeJson);
            Add(command, "@after_json", entry.AfterJson);
            Add(command, "@reason", entry.Reason);
            Add(command, "@request_id", entry.RequestId);
            Add(command, "@source", entry.Source);

            var newId = command.ExecuteScalar();
            entry.Id = Convert.ToInt32(newId);
            entry.IsPersisted = true;
        }
    }

    // ---- Targeted methods for the auth loop -----------------------------
    //
    // Everything above (Get/Save) loads or upserts the WHOLE list -- fine
    // for admin/debug visibility, wrong for per-request work like "does
    // this session hash exist and is it valid". These mirror
    // LeagueRepository.Security.cs's targeted, single-query methods
    // instead: one indexed lookup, not "load everything, search in
    // memory". id allocation uses the sequences created in
    // EnsurePostgresStore, matching this repository's existing
    // app-assigned-id contract for these tables rather than reopening that
    // design.

    public Person CreatePerson(string displayName)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);
        using var transaction = connection.BeginTransaction();

        var newId = (int)(long)NewCommand(connection, transaction,
            "SELECT nextval('idn.people_id_seq');").ExecuteScalar()!;
        var person = new Person
        {
            Id = newId,
            PersonId = Guid.NewGuid(),
            DisplayName = displayName,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };

        using (var command = NewCommand(connection, transaction, @"
            INSERT INTO idn.people (id, person_id, display_name, is_active, created_at)
            VALUES (@id, @person_id, @display_name, @is_active, @created_at);"))
        {
            Add(command, "@id", person.Id);
            Add(command, "@person_id", person.PersonId);
            Add(command, "@display_name", person.DisplayName);
            Add(command, "@is_active", person.IsActive);
            Add(command, "@created_at", person.CreatedAt);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
        return person;
    }

    public PersonCredential CreateCredential(int personRecordId, string userName, string passwordHash)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);
        using var transaction = connection.BeginTransaction();

        var newId = (int)(long)NewCommand(connection, transaction,
            "SELECT nextval('secu.person_credentials_id_seq');").ExecuteScalar()!;
        var credential = new PersonCredential
        {
            Id = newId,
            PersonRecordId = personRecordId,
            UserName = userName,
            PasswordHash = passwordHash,
            SecurityGeneration = 1
        };

        using (var command = NewCommand(connection, transaction, @"
            INSERT INTO secu.person_credentials (id, person_record_id, user_name, password_hash, security_generation)
            VALUES (@id, @person_record_id, @user_name, @password_hash, @security_generation);"))
        {
            Add(command, "@id", credential.Id);
            Add(command, "@person_record_id", credential.PersonRecordId);
            Add(command, "@user_name", credential.UserName);
            Add(command, "@password_hash", credential.PasswordHash);
            Add(command, "@security_generation", credential.SecurityGeneration);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
        return credential;
    }

    // user_name uniqueness relies on the UNIQUE constraint in the DDL above;
    // this is a plain lookup, not itself a race-free "claim this username"
    // operation -- CreateCredential's INSERT is what actually enforces
    // uniqueness (it throws on conflict), so the caller (Signup) must
    // handle that exception, not rely on checking-then-inserting.
    public PersonCredential? GetCredentialByUserName(string userName)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);
        using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT id, person_record_id, user_name, password_hash, must_change_password,
                   failed_login_count, lockout_until, last_password_changed_at, security_generation
            FROM secu.person_credentials
            WHERE user_name = @user_name;";
        Add(command, "@user_name", userName);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        return new PersonCredential
        {
            Id = ReadInt(reader, "id"),
            PersonRecordId = ReadInt(reader, "person_record_id"),
            UserName = ReadString(reader, "user_name"),
            PasswordHash = ReadString(reader, "password_hash"),
            MustChangePassword = ReadBool(reader, "must_change_password"),
            FailedLoginCount = ReadInt(reader, "failed_login_count"),
            LockoutUntil = ReadDateTime(reader, "lockout_until"),
            LastPasswordChangedAt = ReadDateTime(reader, "last_password_changed_at"),
            SecurityGeneration = Convert.ToInt64(reader["security_generation"])
        };
    }

    // Retrieves the active person's credential for recent-authentication checks without accepting a username claim.
    public PersonCredential? GetCredentialByPersonId(Guid personId)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);
        using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT credentials.id, credentials.person_record_id, credentials.user_name,
                   credentials.password_hash, credentials.must_change_password,
                   credentials.failed_login_count, credentials.lockout_until,
                   credentials.last_password_changed_at, credentials.security_generation
            FROM secu.person_credentials credentials
            JOIN idn.people people ON people.id = credentials.person_record_id
            WHERE people.person_id = @person_id AND people.is_active;";
        Add(command, "@person_id", personId);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        return new PersonCredential
        {
            Id = ReadInt(reader, "id"), PersonRecordId = ReadInt(reader, "person_record_id"),
            UserName = ReadString(reader, "user_name"), PasswordHash = ReadString(reader, "password_hash"),
            MustChangePassword = ReadBool(reader, "must_change_password"),
            FailedLoginCount = ReadInt(reader, "failed_login_count"),
            LockoutUntil = ReadDateTime(reader, "lockout_until"),
            LastPasswordChangedAt = ReadDateTime(reader, "last_password_changed_at"),
            SecurityGeneration = Convert.ToInt64(reader["security_generation"])
        };
    }

    // Prevents new player-only handoffs as soon as opt-out commits, even while delivery is pending.
    public bool HasPlayerDataOptOut(Guid personId)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM data.player_data_preferences WHERE person_id=@person AND is_opted_out)",connection);
        command.Parameters.AddWithValue("person",personId);
        return command.ExecuteScalar() is true;
    }

    // Returns only privacy workflow state; Account never reads or stores player statistics here.
    public PlayerDataPrivacyStatus GetPlayerDataPrivacyStatus(Guid personId)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);
        using var preference = connection.CreateCommand();
        preference.CommandText = @"
            SELECT p.is_opted_out, p.current_request_id, r.status, r.requested_at
            FROM data.player_data_preferences p
            LEFT JOIN data.player_data_requests r ON r.request_id = p.current_request_id
            WHERE p.person_id = @person_id;";
        Add(preference, "@person_id", personId);
        using var reader = preference.ExecuteReader();
        if (!reader.Read()) return new(false, null, "not_requested", null, []);
        var optedOut = reader.GetBoolean(0);
        Guid? requestId = reader.IsDBNull(1) ? null : reader.GetGuid(1);
        var status = reader.IsDBNull(2) ? "not_requested" : reader.GetString(2);
        var requestedAt = reader.IsDBNull(3) ? null : ReadDateTime(reader, "requested_at");
        reader.Close();
        var targets = new List<PlayerDataPrivacyTargetStatus>();
        if (requestId is { } id)
        {
            using var targetCommand = connection.CreateCommand();
            targetCommand.CommandText = """
                SELECT p.product_type,p.status,p.completed_at,
                    (SELECT count(*)::int FROM data.privacy_delivery_targets t WHERE t.request_id=p.request_id AND t.product_type=p.product_type),
                    (SELECT count(*)::int FROM data.privacy_delivery_targets t WHERE t.request_id=p.request_id AND t.product_type=p.product_type AND t.delivery_status='completed')
                FROM data.player_data_request_targets p WHERE p.request_id=@request_id ORDER BY p.product_type;
                """;
            Add(targetCommand, "@request_id", id);
            using var targetReader = targetCommand.ExecuteReader();
            while (targetReader.Read()) targets.Add(new(targetReader.GetString(0), targetReader.GetString(1), targetReader.IsDBNull(2) ? null : ReadDateTime(targetReader, "completed_at"),targetReader.GetInt32(3),targetReader.GetInt32(4)));
        }
        return new(optedOut, requestId, status, requestedAt, targets);
    }

    // Atomically records the preference, three required targets, pending directives, and a redacted audit event.
    public Guid CreatePlayerDataOptOutRequest(Guid personId, DateTime now)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);
        using var transaction = connection.BeginTransaction();
        // A person row exists even before the first preference; locking it prevents simultaneous first requests.
        using (var personLock = NewCommand(connection,transaction,"SELECT id FROM idn.people WHERE person_id=@person_id FOR UPDATE;"))
        {
            Add(personLock,"@person_id",personId);
            if (personLock.ExecuteScalar() is null) throw new InvalidOperationException("Account identity is unavailable.");
        }
        using (var existing = NewCommand(connection, transaction, "SELECT current_request_id FROM data.player_data_preferences WHERE person_id=@person_id AND is_opted_out FOR UPDATE;"))
        {
            Add(existing, "@person_id", personId);
            var existingId = existing.ExecuteScalar();
            if (existingId is Guid id) { transaction.Commit(); return id; }
        }
        var requestId = Guid.NewGuid();
        using (var request = NewCommand(connection, transaction, @"
            INSERT INTO data.player_data_requests(request_id,person_id,request_type,status,requested_at)
            VALUES(@request_id,@person_id,'permanent_player_data_erasure','processing',@requested_at);"))
        { Add(request,"@request_id",requestId); Add(request,"@person_id",personId); Add(request,"@requested_at",now); request.ExecuteNonQuery(); }
        foreach (var product in new[] { ProductTypes.League, ProductTypes.Tournament, ProductTypes.PlayerProfile })
        {
            using var target = NewCommand(connection, transaction, "INSERT INTO data.player_data_request_targets(request_id,product_type,status) VALUES(@request_id,@product,'pending');");
            Add(target,"@request_id",requestId); Add(target,"@product",product); target.ExecuteNonQuery();
            using var outbox = NewCommand(connection, transaction, @"
                INSERT INTO data.privacy_outbox(message_id,request_id,target_product,event_type,payload)
                VALUES(@message_id,@request_id,@product,'person.player_data_erasure_requested.v1',CAST(@payload AS jsonb));");
            Add(outbox,"@message_id",Guid.NewGuid()); Add(outbox,"@request_id",requestId); Add(outbox,"@product",product);
            Add(outbox,"@payload",System.Text.Json.JsonSerializer.Serialize(new { requestId, personId, requestedAt = now, irreversible = true })); outbox.ExecuteNonQuery();
        }
        // Snapshot known retained installations atomically; the worker also discovers future or previously unconfigured destinations.
        using (var scopes = NewCommand(connection,transaction,"""
            INSERT INTO data.privacy_delivery_targets(request_id,product_type,installation_key)
            SELECT @request,product_type,installation_key FROM data.product_installations
            WHERE product_type='tournament' AND lifecycle_status<>'deleted'
            UNION ALL SELECT @request,'player_profile',@profile WHERE @profile IS NOT NULL
            ON CONFLICT DO NOTHING
            """))
        {
            scopes.Parameters.AddWithValue("request",requestId);
            scopes.Parameters.Add("profile",NpgsqlTypes.NpgsqlDbType.Text).Value=(object?)_profilePrivacyInstallationKey??DBNull.Value;
            scopes.ExecuteNonQuery();
        }
        using (var preference = NewCommand(connection, transaction, @"
            INSERT INTO data.player_data_preferences(person_id,is_opted_out,updated_at,current_request_id)
            VALUES(@person_id,true,@updated_at,@request_id)
            ON CONFLICT(person_id) DO UPDATE SET is_opted_out=true,updated_at=EXCLUDED.updated_at,current_request_id=EXCLUDED.current_request_id;"))
        { Add(preference,"@person_id",personId); Add(preference,"@updated_at",now); Add(preference,"@request_id",requestId); preference.ExecuteNonQuery(); }
        using (var audit = NewCommand(connection, transaction, @"
            INSERT INTO data.audit_log(created_at,actor_person_id,actor_role,area,action,detail,target_type,target_id,reason,request_id,source)
            VALUES(@now,@person_id,'person','privacy','player_data_erasure_requested','Permanent player-data erasure requested','privacy_request',@request_id,'Authenticated irreversible opt-out',@request_id,'AccountRepository');"))
        { Add(audit,"@now",now); Add(audit,"@person_id",personId); Add(audit,"@request_id",requestId.ToString()); audit.ExecuteNonQuery(); }
        transaction.Commit();
        return requestId;
    }

    public Person? GetPersonById(int id)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, person_id, display_name, is_active, created_at FROM idn.people WHERE id = @id;";
        Add(command, "@id", id);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        return new Person
        {
            Id = ReadInt(reader, "id"),
            PersonId = ReadGuid(reader, "person_id"),
            DisplayName = ReadString(reader, "display_name"),
            IsActive = ReadBool(reader, "is_active", true),
            CreatedAt = ReadDateTime(reader, "created_at") ?? DateTime.UtcNow
        };
    }

    public Person? GetPersonByPersonId(Guid personId)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, person_id, display_name, is_active, created_at FROM idn.people WHERE person_id = @person_id;";
        Add(command, "@person_id", personId);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        return new Person
        {
            Id = ReadInt(reader, "id"),
            PersonId = ReadGuid(reader, "person_id"),
            DisplayName = ReadString(reader, "display_name"),
            IsActive = ReadBool(reader, "is_active", true),
            CreatedAt = ReadDateTime(reader, "created_at") ?? DateTime.UtcNow
        };
    }

    // Atomic increment-then-maybe-lock in one UPDATE, matching
    // LeagueRepository.cs's failed_login_count CASE pattern -- avoids a
    // read-then-write race between concurrent failed attempts.
    public void RecordFailedLogin(int credentialId, int lockoutThreshold, TimeSpan lockoutDuration, DateTime now)
    {
        var threshold = Math.Max(1, lockoutThreshold);
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);
        using var command = connection.CreateCommand();
        command.CommandText = @"
            UPDATE secu.person_credentials
            SET failed_login_count = CASE
                    WHEN failed_login_count + 1 >= @threshold THEN 0
                    ELSE failed_login_count + 1
                END,
                lockout_until = CASE
                    WHEN failed_login_count + 1 >= @threshold THEN @lockout_until
                    ELSE lockout_until
                END
            WHERE id = @id;";
        Add(command, "@threshold", threshold);
        Add(command, "@lockout_until", now.Add(lockoutDuration));
        Add(command, "@id", credentialId);
        command.ExecuteNonQuery();
    }

    public void ResetLoginFailures(int credentialId)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);
        using var command = connection.CreateCommand();
        command.CommandText = @"
            UPDATE secu.person_credentials
            SET failed_login_count = 0,
                lockout_until = NULL
            WHERE id = @id
              AND (failed_login_count <> 0 OR lockout_until IS NOT NULL);";
        Add(command, "@id", credentialId);
        command.ExecuteNonQuery();
    }

    // Bumping the generation instantly invalidates every session created
    // under the old value, since ValidateAndTouchSession below requires an
    // exact match -- real "log out everywhere" capability, matching
    // PoolLeagueWeb's use of login_accounts.security_generation.
    public void BumpCredentialSecurityGeneration(int credentialId)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE secu.person_credentials SET security_generation = security_generation + 1 WHERE id = @id;";
        Add(command, "@id", credentialId);
        command.ExecuteNonQuery();
    }

    public PersonSession CreateSession(int personRecordId, string sessionTokenHash, long securityGeneration, DateTime now)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);
        using var transaction = connection.BeginTransaction();

        var newId = (int)(long)NewCommand(connection, transaction,
            "SELECT nextval('secu.person_sessions_id_seq');").ExecuteScalar()!;
        var session = new PersonSession
        {
            Id = newId,
            PersonRecordId = personRecordId,
            SessionToken = sessionTokenHash,
            CreatedAt = now,
            LastActivityAt = now,
            SecurityGeneration = securityGeneration
        };

        using (var command = NewCommand(connection, transaction, @"
            INSERT INTO secu.person_sessions (id, person_record_id, session_token, created_at, last_activity_at, security_generation)
            VALUES (@id, @person_record_id, @session_token, @created_at, @last_activity_at, @security_generation);"))
        {
            Add(command, "@id", session.Id);
            Add(command, "@person_record_id", session.PersonRecordId);
            Add(command, "@session_token", session.SessionToken);
            Add(command, "@created_at", session.CreatedAt);
            Add(command, "@last_activity_at", session.LastActivityAt);
            Add(command, "@security_generation", session.SecurityGeneration);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
        return session;
    }

    // Single query does both the validity check AND the sliding-window
    // refresh (bumping last_activity_at forward), matching the spirit of
    // LeagueRepository's ValidateAccountSession CTE -- one round trip, no
    // separate read-then-write. Returns the owning PersonRecordId if (and
    // only if) the session is unrevoked, within the inactivity window, and
    // still matches the credential's CURRENT security generation.
    public int? ValidateAndTouchSession(string sessionTokenHash, TimeSpan inactivityWindow, DateTime now)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);
        using var command = connection.CreateCommand();
        command.CommandText = @"
            WITH valid AS (
                SELECT sessions.id, sessions.person_record_id
                FROM secu.person_sessions sessions
                JOIN secu.person_credentials credentials
                  ON credentials.person_record_id = sessions.person_record_id
                JOIN idn.people people
                  ON people.id = sessions.person_record_id
                WHERE sessions.session_token = @session_token
                  AND sessions.revoked_at IS NULL
                  AND sessions.last_activity_at > @cutoff
                  AND sessions.security_generation = credentials.security_generation
                  AND people.is_active
                FOR UPDATE OF sessions
            ),
            touched AS (
                UPDATE secu.person_sessions sessions
                SET last_activity_at = @now
                FROM valid
                WHERE sessions.id = valid.id
                RETURNING sessions.person_record_id
            )
            SELECT person_record_id FROM touched;";
        Add(command, "@session_token", sessionTokenHash);
        Add(command, "@cutoff", now.Subtract(inactivityWindow));
        Add(command, "@now", now);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadInt(reader, "person_record_id") : null;
    }

    public void RevokeSession(string sessionTokenHash, DateTime now)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);
        using var command = connection.CreateCommand();
        command.CommandText = @"
            UPDATE secu.person_sessions
            SET revoked_at = @now
            WHERE session_token = @session_token
              AND revoked_at IS NULL;";
        Add(command, "@now", now);
        Add(command, "@session_token", sessionTokenHash);
        command.ExecuteNonQuery();
    }

    public IssuedIdentityToken RecordIssuedToken(IssuedIdentityToken token)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);
        using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO idn.issued_identity_tokens (token_id, person_id, issued_at, expires_at, issued_to_product_type, purpose, installation_key, account_generation)
            VALUES (@token_id, @person_id, @issued_at, @expires_at, @issued_to_product_type, @purpose, @installation_key, @account_generation);";
        Add(command, "@token_id", token.TokenId);
        Add(command, "@person_id", token.PersonId);
        Add(command, "@issued_at", token.IssuedAt);
        Add(command, "@expires_at", token.ExpiresAt);
        Add(command, "@issued_to_product_type", token.IssuedToProductType);
        Add(command, "@purpose", token.Purpose);
        command.Parameters.Add("installation_key", NpgsqlTypes.NpgsqlDbType.Text).Value = (object?)token.InstallationKey ?? DBNull.Value;
        command.Parameters.Add("account_generation", NpgsqlTypes.NpgsqlDbType.Bigint).Value = (object?)token.AccountGeneration ?? DBNull.Value;
        command.ExecuteNonQuery();
        return token;
    }

    // Single-entry convenience wrapper around the same insert-only logic
    // SyncAuditLog uses, for callers (the auth service) that want to log
    // one event without building a whole AccountState.
    public void AppendAuditEntry(AccountAuditLogEntry entry)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);
        using var transaction = connection.BeginTransaction();
        SyncAuditLog(connection, transaction, new List<AccountAuditLogEntry> { entry });
        transaction.Commit();
    }

    // Creates identity, credential, and primary email as one unit so a uniqueness race cannot leave an orphan person.
    public EmailSignupStoreResult CreateAccountWithEmail(
        string userName,
        string passwordHash,
        string displayName,
        string emailAddress,
        string normalizedEmail,
        DateTime now)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);
        using var transaction = connection.BeginTransaction();

        using (var duplicate = NewCommand(connection, transaction, @"
            SELECT
                EXISTS (SELECT 1 FROM secu.person_credentials WHERE lower(user_name) = lower(@user_name)),
                EXISTS (SELECT 1 FROM secu.person_email_contacts WHERE normalized_email = @normalized_email);"))
        {
            Add(duplicate, "@user_name", userName);
            Add(duplicate, "@normalized_email", normalizedEmail);
            using var reader = duplicate.ExecuteReader();
            reader.Read();
            if (reader.GetBoolean(0)) return new(EmailSignupStoreStatus.UserNameTaken, null, null);
            if (reader.GetBoolean(1)) return new(EmailSignupStoreStatus.EmailTaken, null, null);
        }

        var personId = (int)(long)NewCommand(connection, transaction, "SELECT nextval('idn.people_id_seq');").ExecuteScalar()!;
        var credentialId = (int)(long)NewCommand(connection, transaction, "SELECT nextval('secu.person_credentials_id_seq');").ExecuteScalar()!;
        var contactId = (int)(long)NewCommand(connection, transaction, "SELECT nextval('secu.person_email_contacts_id_seq');").ExecuteScalar()!;
        var person = new Person { Id = personId, PersonId = Guid.NewGuid(), DisplayName = displayName, IsActive = true, CreatedAt = now };
        var contact = new PersonEmailContact(contactId, personId, emailAddress, normalizedEmail, true, null, now, now);

        try
        {
            using (var insert = NewCommand(connection, transaction, @"
                INSERT INTO idn.people(id,person_id,display_name,is_active,created_at)
                VALUES(@id,@person_id,@display_name,true,@now);
                INSERT INTO secu.person_credentials(id,person_record_id,user_name,password_hash,security_generation)
                VALUES(@credential_id,@id,@user_name,@password_hash,1);
                INSERT INTO secu.person_email_contacts(id,person_record_id,email_address,normalized_email,is_primary,created_at,updated_at)
                VALUES(@contact_id,@id,@email_address,@normalized_email,true,@now,@now);"))
            {
                Add(insert, "@id", person.Id);
                Add(insert, "@person_id", person.PersonId);
                Add(insert, "@display_name", person.DisplayName);
                Add(insert, "@credential_id", credentialId);
                Add(insert, "@user_name", userName);
                Add(insert, "@password_hash", passwordHash);
                Add(insert, "@contact_id", contactId);
                Add(insert, "@email_address", emailAddress);
                Add(insert, "@normalized_email", normalizedEmail);
                Add(insert, "@now", now);
                insert.ExecuteNonQuery();
            }
            using (var audit = NewCommand(connection, transaction, @"
                INSERT INTO data.audit_log(created_at,actor_person_id,actor_role,area,action,detail,target_type,target_id,source)
                VALUES(@now,@person_id,'person','auth','signup','New Account identity created','person',@target_id,'AccountRepository');"))
            {
                Add(audit, "@now", now);
                Add(audit, "@person_id", person.PersonId);
                Add(audit, "@target_id", person.PersonId.ToString());
                audit.ExecuteNonQuery();
            }
            transaction.Commit();
            return new(EmailSignupStoreStatus.Success, person, contact);
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            transaction.Rollback();
            return exception.ConstraintName?.Contains("email", StringComparison.OrdinalIgnoreCase) == true
                ? new(EmailSignupStoreStatus.EmailTaken, null, null)
                : new(EmailSignupStoreStatus.UserNameTaken, null, null);
        }
    }

    // Issues one active purpose-bound token and a metadata-only delivery row in the same transaction.
    public EmailTokenTarget? CreateEmailToken(Guid personId, string purpose, string templateKey, string tokenHash, DateTime now, DateTime expiresAt)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);
        using var transaction = connection.BeginTransaction();
        using var targetCommand = NewCommand(connection, transaction, @"
            SELECT people.id, people.person_id, people.display_name,
                   contacts.id AS contact_id, contacts.email_address, contacts.verified_at
            FROM idn.people people
            JOIN secu.person_email_contacts contacts ON contacts.person_record_id=people.id AND contacts.is_primary
            LEFT JOIN comm.suppressions suppressions ON suppressions.contact_id=contacts.id AND suppressions.lifted_at IS NULL
            WHERE people.person_id=@person_id AND people.is_active AND suppressions.contact_id IS NULL
            FOR UPDATE OF contacts;");
        Add(targetCommand, "@person_id", personId);
        using var reader = targetCommand.ExecuteReader();
        if (!reader.Read()) return null;
        var personRecordId = ReadInt(reader, "id");
        var contactId = ReadInt(reader, "contact_id");
        var email = ReadString(reader, "email_address");
        var displayName = ReadString(reader, "display_name");
        var verified = !reader.IsDBNull(reader.GetOrdinal("verified_at"));
        reader.Close();
        if (purpose == AccountEmailPurposes.VerifyEmail && verified) return null;
        if (purpose == AccountEmailPurposes.PasswordRecovery && !verified) return null;

        using (var revoke = NewCommand(connection, transaction, @"
            UPDATE secu.one_time_tokens SET revoked_at=@now
            WHERE person_record_id=@person_record_id AND purpose=@purpose
              AND consumed_at IS NULL AND revoked_at IS NULL AND expires_at>@now;"))
        {
            Add(revoke, "@now", now); Add(revoke, "@person_record_id", personRecordId); Add(revoke, "@purpose", purpose);
            revoke.ExecuteNonQuery();
        }
        var tokenId = Guid.NewGuid();
        var messageId = Guid.NewGuid();
        using (var insert = NewCommand(connection, transaction, @"
            INSERT INTO secu.one_time_tokens(token_id,person_record_id,contact_id,purpose,token_hash,created_at,expires_at)
            VALUES(@token_id,@person_record_id,@contact_id,@purpose,@token_hash,@now,@expires_at);
            INSERT INTO comm.outbound_messages(message_id,person_record_id,contact_id,template_key,status,created_at)
            VALUES(@message_id,@person_record_id,@contact_id,@template_key,'pending',@now);"))
        {
            Add(insert, "@token_id", tokenId); Add(insert, "@person_record_id", personRecordId);
            Add(insert, "@contact_id", contactId); Add(insert, "@purpose", purpose); Add(insert, "@token_hash", tokenHash);
            Add(insert, "@now", now); Add(insert, "@expires_at", expiresAt); Add(insert, "@message_id", messageId);
            Add(insert, "@template_key", templateKey); insert.ExecuteNonQuery();
        }
        transaction.Commit();
        return new(tokenId, messageId, personRecordId, personId, contactId, email, displayName, purpose, templateKey, expiresAt);
    }

    public EmailContactStatus? GetEmailStatus(Guid personId)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open(); SetSchemaSearchPath(connection);
        using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT contacts.email_address,contacts.verified_at
            FROM secu.person_email_contacts contacts
            JOIN idn.people people ON people.id=contacts.person_record_id
            WHERE people.person_id=@person_id AND contacts.is_primary;";
        Add(command, "@person_id", personId);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        var email = ReadString(reader, "email_address");
        return new(AccountEmailAccessService.MaskEmail(email), !reader.IsDBNull(reader.GetOrdinal("verified_at")), ReadDateTime(reader, "verified_at"));
    }

    public TokenConsumeResult ConsumeVerificationToken(string tokenHash, DateTime now)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open(); SetSchemaSearchPath(connection);
        using var transaction = connection.BeginTransaction();
        using var command = NewCommand(connection, transaction, @"
            SELECT tokens.token_id,tokens.person_record_id,tokens.contact_id,tokens.expires_at,tokens.consumed_at,tokens.revoked_at,people.person_id
            FROM secu.one_time_tokens tokens JOIN idn.people people ON people.id=tokens.person_record_id
            WHERE tokens.token_hash=@token_hash AND tokens.purpose='verify_email' FOR UPDATE;");
        Add(command, "@token_hash", tokenHash);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return new(TokenConsumeStatus.Invalid);
        var tokenId = reader.GetGuid(0); var personRecordId = reader.GetInt32(1); var contactId = reader.GetInt32(2);
        var expires = ReadDateTime(reader, "expires_at")!.Value; var consumed = !reader.IsDBNull(4); var revoked = !reader.IsDBNull(5); var externalId = reader.GetGuid(6);
        reader.Close();
        if (consumed || revoked) return new(TokenConsumeStatus.AlreadyUsed);
        if (expires <= now) return new(TokenConsumeStatus.Expired);
        using (var update = NewCommand(connection, transaction, @"
            UPDATE secu.one_time_tokens SET consumed_at=@now WHERE token_id=@token_id;
            UPDATE secu.person_email_contacts SET verified_at=COALESCE(verified_at,@now),updated_at=@now WHERE id=@contact_id;
            UPDATE secu.one_time_tokens SET revoked_at=@now WHERE person_record_id=@person_record_id AND purpose='verify_email' AND token_id<>@token_id AND consumed_at IS NULL AND revoked_at IS NULL;"))
        {
            Add(update, "@now", now); Add(update, "@token_id", tokenId); Add(update, "@contact_id", contactId); Add(update, "@person_record_id", personRecordId); update.ExecuteNonQuery();
        }
        InsertEmailAudit(connection, transaction, now, externalId, "email_verified", "Primary email verified", "email_contact", contactId.ToString());
        transaction.Commit();
        return new(TokenConsumeStatus.Success, externalId, personRecordId);
    }

    public PasswordRecoveryTarget? FindPasswordRecoveryTarget(string normalizedIdentifier)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open(); SetSchemaSearchPath(connection);
        using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT people.id,people.person_id,people.display_name,credentials.id AS credential_id,contacts.id AS contact_id,contacts.email_address
            FROM idn.people people
            JOIN secu.person_credentials credentials ON credentials.person_record_id=people.id
            JOIN secu.person_email_contacts contacts ON contacts.person_record_id=people.id AND contacts.is_primary AND contacts.verified_at IS NOT NULL
            LEFT JOIN comm.suppressions suppressions ON suppressions.contact_id=contacts.id AND suppressions.lifted_at IS NULL
            WHERE people.is_active AND suppressions.contact_id IS NULL
              AND (lower(credentials.user_name)=@identifier OR contacts.normalized_email=@identifier)
            LIMIT 1;";
        Add(command, "@identifier", normalizedIdentifier);
        using var reader = command.ExecuteReader();
        return !reader.Read() ? null : new(ReadInt(reader,"id"),ReadGuid(reader,"person_id"),ReadInt(reader,"credential_id"),ReadInt(reader,"contact_id"),ReadString(reader,"email_address"),ReadString(reader,"display_name"));
    }

    public TokenConsumeResult ExchangeRecoveryToken(string recoveryHash, string resetSessionHash, DateTime now, DateTime resetExpiresAt)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open(); SetSchemaSearchPath(connection);
        using var transaction = connection.BeginTransaction();
        using var command = NewCommand(connection, transaction, @"
            SELECT tokens.token_id,tokens.person_record_id,tokens.contact_id,tokens.expires_at,tokens.consumed_at,tokens.revoked_at,people.person_id
            FROM secu.one_time_tokens tokens JOIN idn.people people ON people.id=tokens.person_record_id
            WHERE tokens.token_hash=@token_hash AND tokens.purpose='password_recovery' FOR UPDATE;");
        Add(command, "@token_hash", recoveryHash);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return new(TokenConsumeStatus.Invalid);
        var tokenId=reader.GetGuid(0);var personRecordId=reader.GetInt32(1);var contactId=reader.GetInt32(2);var expires=ReadDateTime(reader,"expires_at")!.Value;var consumed=!reader.IsDBNull(4);var revoked=!reader.IsDBNull(5);var personId=reader.GetGuid(6);reader.Close();
        if (consumed || revoked) return new(TokenConsumeStatus.AlreadyUsed);
        if (expires <= now) return new(TokenConsumeStatus.Expired);
        using (var update = NewCommand(connection, transaction, @"
            UPDATE secu.one_time_tokens SET consumed_at=@now WHERE token_id=@token_id;
            UPDATE secu.one_time_tokens SET revoked_at=@now WHERE person_record_id=@person_record_id AND purpose='password_reset_session' AND consumed_at IS NULL AND revoked_at IS NULL;
            INSERT INTO secu.one_time_tokens(token_id,person_record_id,contact_id,purpose,token_hash,created_at,expires_at)
            VALUES(@reset_id,@person_record_id,@contact_id,'password_reset_session',@reset_hash,@now,@reset_expires);"))
        {
            Add(update,"@now",now);Add(update,"@token_id",tokenId);Add(update,"@person_record_id",personRecordId);Add(update,"@contact_id",contactId);Add(update,"@reset_id",Guid.NewGuid());Add(update,"@reset_hash",resetSessionHash);Add(update,"@reset_expires",resetExpiresAt);update.ExecuteNonQuery();
        }
        transaction.Commit(); return new(TokenConsumeStatus.Success,personId,personRecordId);
    }

    public TokenConsumeResult ResetPassword(string resetSessionHash, string passwordHash, DateTime now)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open(); SetSchemaSearchPath(connection);
        using var transaction = connection.BeginTransaction();
        using var command = NewCommand(connection, transaction, @"
            SELECT tokens.token_id,tokens.person_record_id,tokens.expires_at,tokens.consumed_at,tokens.revoked_at,people.person_id,credentials.id AS credential_id
            FROM secu.one_time_tokens tokens
            JOIN idn.people people ON people.id=tokens.person_record_id
            JOIN secu.person_credentials credentials ON credentials.person_record_id=people.id
            WHERE tokens.token_hash=@token_hash AND tokens.purpose='password_reset_session' FOR UPDATE OF tokens,credentials;");
        Add(command,"@token_hash",resetSessionHash);
        using var reader=command.ExecuteReader();if(!reader.Read())return new(TokenConsumeStatus.Invalid);
        var tokenId=reader.GetGuid(0);var personRecordId=reader.GetInt32(1);var expires=ReadDateTime(reader,"expires_at")!.Value;var consumed=!reader.IsDBNull(3);var revoked=!reader.IsDBNull(4);var personId=reader.GetGuid(5);var credentialId=reader.GetInt32(6);reader.Close();
        if(consumed||revoked)return new(TokenConsumeStatus.AlreadyUsed);if(expires<=now)return new(TokenConsumeStatus.Expired);
        using(var update=NewCommand(connection,transaction,@"
            UPDATE secu.one_time_tokens SET consumed_at=@now WHERE token_id=@token_id;
            UPDATE secu.person_credentials SET password_hash=@password_hash,last_password_changed_at=@now,security_generation=security_generation+1,failed_login_count=0,lockout_until=NULL WHERE id=@credential_id;
            UPDATE secu.person_sessions SET revoked_at=COALESCE(revoked_at,@now) WHERE person_record_id=@person_record_id;
            UPDATE secu.one_time_tokens SET revoked_at=@now WHERE person_record_id=@person_record_id AND token_id<>@token_id AND consumed_at IS NULL AND revoked_at IS NULL;"))
        {Add(update,"@now",now);Add(update,"@token_id",tokenId);Add(update,"@password_hash",passwordHash);Add(update,"@credential_id",credentialId);Add(update,"@person_record_id",personRecordId);update.ExecuteNonQuery();}
        InsertEmailAudit(connection,transaction,now,personId,"password_reset","Password changed through verified email recovery","person",personId.ToString());
        transaction.Commit();return new(TokenConsumeStatus.Success,personId,personRecordId);
    }

    public void RecordEmailDelivery(Guid messageId, string transportKind, AccountEmailDeliveryResult result, DateTime attemptedAt, DateTime completedAt)
    {
        using var connection=new NpgsqlConnection(_postgresConnectionString);connection.Open();SetSchemaSearchPath(connection);using var transaction=connection.BeginTransaction();
        using(var update=NewCommand(connection,transaction,@"
            UPDATE comm.outbound_messages SET status=@status,completed_at=@completed_at,result_code=@result_code,attempt_count=attempt_count+1 WHERE message_id=@message_id;
            INSERT INTO comm.delivery_attempts(attempt_id,message_id,attempted_at,completed_at,transport_kind,outcome,result_code,retryable)
            VALUES(@attempt_id,@message_id,@attempted_at,@completed_at,@transport_kind,@outcome,@result_code,@retryable);"))
        {Add(update,"@status",result.Succeeded?"sent":"failed");Add(update,"@completed_at",completedAt);Add(update,"@result_code",result.ResultCode[..Math.Min(80,result.ResultCode.Length)]);Add(update,"@message_id",messageId);Add(update,"@attempt_id",Guid.NewGuid());Add(update,"@attempted_at",attemptedAt);Add(update,"@transport_kind",transportKind);Add(update,"@outcome",result.Succeeded?"sent":"failed");Add(update,"@retryable",result.Retryable);update.ExecuteNonQuery();}
        transaction.Commit();
    }

    // Atomically checks both the account/contact and network-source dimensions before consuming either allowance.
    public bool TryConsumeAbuseAllowance(string scope, string subjectHash, string sourceHash, DateTime windowStartedAt, int subjectLimit, int sourceLimit, DateTime now)
    {
        using var connection = new NpgsqlConnection(_postgresConnectionString);
        connection.Open();
        SetSchemaSearchPath(connection);
        using var transaction = connection.BeginTransaction();
        using var command = NewCommand(connection, transaction, @"
            DELETE FROM secu.abuse_windows WHERE window_started_at < @prune_before;
            INSERT INTO secu.abuse_windows(scope,key_kind,key_hash,window_started_at,request_count,last_seen_at)
            VALUES(@scope,'subject',@subject_hash,@window_started_at,1,@now)
            ON CONFLICT(scope,key_kind,key_hash,window_started_at)
            DO UPDATE SET request_count=secu.abuse_windows.request_count+1,last_seen_at=EXCLUDED.last_seen_at
            RETURNING request_count;");
        Add(command, "@prune_before", now.AddDays(-2));
        Add(command, "@scope", scope);
        Add(command, "@subject_hash", subjectHash);
        Add(command, "@window_started_at", windowStartedAt);
        Add(command, "@now", now);
        var subjectCount = Convert.ToInt32(command.ExecuteScalar());

        using var sourceCommand = NewCommand(connection, transaction, @"
            INSERT INTO secu.abuse_windows(scope,key_kind,key_hash,window_started_at,request_count,last_seen_at)
            VALUES(@scope,'source',@source_hash,@window_started_at,1,@now)
            ON CONFLICT(scope,key_kind,key_hash,window_started_at)
            DO UPDATE SET request_count=secu.abuse_windows.request_count+1,last_seen_at=EXCLUDED.last_seen_at
            RETURNING request_count;");
        Add(sourceCommand, "@scope", scope);
        Add(sourceCommand, "@source_hash", sourceHash);
        Add(sourceCommand, "@window_started_at", windowStartedAt);
        Add(sourceCommand, "@now", now);
        var sourceCount = Convert.ToInt32(sourceCommand.ExecuteScalar());

        if (subjectCount > subjectLimit || sourceCount > sourceLimit)
        {
            transaction.Rollback();
            return false;
        }
        transaction.Commit();
        return true;
    }

    private static void InsertEmailAudit(NpgsqlConnection connection,NpgsqlTransaction transaction,DateTime now,Guid personId,string action,string detail,string targetType,string targetId)
    {
        using var audit=NewCommand(connection,transaction,@"INSERT INTO data.audit_log(created_at,actor_person_id,actor_role,area,action,detail,target_type,target_id,source) VALUES(@now,@person_id,'person','auth',@action,@detail,@target_type,@target_id,'AccountRepository');");
        Add(audit,"@now",now);Add(audit,"@person_id",personId);Add(audit,"@action",action);Add(audit,"@detail",detail);Add(audit,"@target_type",targetType);Add(audit,"@target_id",targetId);audit.ExecuteNonQuery();
    }

    // ---- Shared helpers, matching LeagueRepository's exactly -------------

    private static NpgsqlCommand NewCommand(NpgsqlConnection connection, NpgsqlTransaction transaction, string commandText) =>
        new(commandText, connection, transaction);

    private static void Add(NpgsqlCommand command, string name, object? value) =>
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);

    private static string ReadString(IDataRecord reader, string name, string fallback = "") =>
        reader.IsDBNull(reader.GetOrdinal(name)) ? fallback : reader.GetString(reader.GetOrdinal(name));

    private static int ReadInt(IDataRecord reader, string name, int fallback = 0) =>
        reader.IsDBNull(reader.GetOrdinal(name)) ? fallback : Convert.ToInt32(reader.GetValue(reader.GetOrdinal(name)));

    private static bool ReadBool(IDataRecord reader, string name, bool fallback = false) =>
        reader.IsDBNull(reader.GetOrdinal(name)) ? fallback : Convert.ToBoolean(reader.GetValue(reader.GetOrdinal(name)));

    private static Guid ReadGuid(IDataRecord reader, string name) =>
        reader.IsDBNull(reader.GetOrdinal(name)) ? Guid.Empty : (Guid)reader.GetValue(reader.GetOrdinal(name));

    private static DateTime? ReadDateTime(IDataRecord reader, string name) =>
        reader.IsDBNull(reader.GetOrdinal(name)) ? null : DateTime.SpecifyKind(Convert.ToDateTime(reader.GetValue(reader.GetOrdinal(name))), DateTimeKind.Utc);
}
