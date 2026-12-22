using Npgsql;
using NpgsqlTypes;
using PocketRankingsAccount.Models;

namespace PocketRankingsAccount.Services;

// Owns the installation-level privacy ledger. All claims and acknowledgements are fenced by a durable attempt ID.
public sealed class PrivacyDeliveryStore(IConfiguration configuration, PrivacyDeliveryOptions options)
{
    public const int MaximumAttempts = 8;
    private readonly string connectionString = configuration.GetConnectionString("PostgresDatabase")!;

    // Additive schema deliberately keeps the original per-product request/outbox as the customer-facing summary.
    internal static void EnsureSchema(NpgsqlConnection connection)
    {
        using var command = new NpgsqlCommand("""
            BEGIN;
            CREATE TABLE IF NOT EXISTS data.privacy_delivery_destinations (
                product_type text NOT NULL CHECK (product_type IN ('tournament','player_profile')),
                installation_key text NOT NULL CHECK (installation_key ~ '^[a-z0-9][a-z0-9-]{1,98}[a-z0-9]$'),
                endpoint_url text NOT NULL,
                receipt_key_id uuid NOT NULL,
                receipt_public_key_pem text NOT NULL CHECK (length(receipt_public_key_pem) BETWEEN 100 AND 12000 AND position('PRIVATE KEY' in receipt_public_key_pem)=0),
                enabled boolean NOT NULL DEFAULT false,
                valid_from timestamptz NOT NULL,
                valid_until timestamptz NOT NULL,
                revoked_at timestamptz,
                PRIMARY KEY(product_type,installation_key),
                CHECK (valid_until>valid_from)
            );
            CREATE TABLE IF NOT EXISTS data.privacy_delivery_targets (
                request_id uuid NOT NULL REFERENCES data.player_data_requests(request_id) ON DELETE RESTRICT,
                product_type text NOT NULL CHECK (product_type IN ('tournament','player_profile')),
                installation_key text NOT NULL,
                delivery_status text NOT NULL DEFAULT 'pending' CHECK (delivery_status IN ('pending','in_flight','completed','needs_attention')),
                attempt_count integer NOT NULL DEFAULT 0 CHECK (attempt_count>=0),
                next_attempt_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
                active_attempt_id uuid,
                lease_until timestamptz,
                completed_at timestamptz,
                receipt_key_id uuid,
                last_failure_code text,
                PRIMARY KEY(request_id,product_type,installation_key),
                CHECK ((delivery_status='in_flight')=(active_attempt_id IS NOT NULL AND lease_until IS NOT NULL)),
                CHECK ((delivery_status='completed')=(completed_at IS NOT NULL AND receipt_key_id IS NOT NULL))
            );
            CREATE INDEX IF NOT EXISTS ix_privacy_delivery_due ON data.privacy_delivery_targets(next_attempt_at,request_id)
                WHERE delivery_status='pending';
            CREATE INDEX IF NOT EXISTS ix_privacy_delivery_lease ON data.privacy_delivery_targets(lease_until)
                WHERE delivery_status='in_flight';
            CREATE TABLE IF NOT EXISTS data.privacy_delivery_attempts (
                attempt_id uuid PRIMARY KEY,
                request_id uuid NOT NULL,
                product_type text NOT NULL,
                installation_key text NOT NULL,
                started_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP,
                finished_at timestamptz,
                outcome text NOT NULL DEFAULT 'in_flight' CHECK (outcome IN ('in_flight','completed','retry','needs_attention','lease_expired')),
                http_status integer CHECK (http_status BETWEEN 100 AND 599),
                result_code text,
                receipt_key_id uuid,
                FOREIGN KEY(request_id,product_type,installation_key)
                    REFERENCES data.privacy_delivery_targets(request_id,product_type,installation_key) ON DELETE RESTRICT,
                CHECK ((outcome='in_flight')=(finished_at IS NULL))
            );
            CREATE INDEX IF NOT EXISTS ix_privacy_delivery_attempt_scope
                ON data.privacy_delivery_attempts(request_id,product_type,installation_key,started_at DESC);

            -- An attempt can be finalized once; the retained evidence is immutable afterward.
            CREATE OR REPLACE FUNCTION data.guard_privacy_delivery_attempt() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
              IF TG_OP='DELETE' OR OLD.outcome<>'in_flight' THEN RAISE EXCEPTION 'Privacy attempt evidence is append-only'; END IF;
              IF NEW.attempt_id<>OLD.attempt_id OR NEW.request_id<>OLD.request_id OR NEW.product_type<>OLD.product_type
                 OR NEW.installation_key<>OLD.installation_key OR NEW.started_at<>OLD.started_at OR NEW.outcome='in_flight'
              THEN RAISE EXCEPTION 'Privacy attempt identity is immutable'; END IF;
              RETURN NEW;
            END; $$;
            DROP TRIGGER IF EXISTS privacy_delivery_attempt_evidence ON data.privacy_delivery_attempts;
            CREATE TRIGGER privacy_delivery_attempt_evidence BEFORE UPDATE OR DELETE ON data.privacy_delivery_attempts
                FOR EACH ROW EXECUTE FUNCTION data.guard_privacy_delivery_attempt();

            -- A protected database operator can explicitly replay a restored installation or retry remediated dead letters.
            CREATE OR REPLACE FUNCTION data.requeue_privacy_delivery(p_product text,p_installation text,p_reason text)
                RETURNS integer LANGUAGE plpgsql AS $$
            DECLARE affected uuid[]; changed integer;
            BEGIN
              IF p_product NOT IN ('tournament','player_profile') OR p_reason NOT IN ('restore_replay','retry_after_remediation')
              THEN RAISE EXCEPTION 'Invalid privacy recovery scope'; END IF;
              PERFORM pg_advisory_xact_lock(593107,1);
              PERFORM 1 FROM data.privacy_delivery_targets WHERE product_type=p_product AND installation_key=p_installation FOR UPDATE;
              IF EXISTS(SELECT 1 FROM data.privacy_delivery_targets WHERE product_type=p_product AND installation_key=p_installation AND delivery_status='in_flight')
              THEN RAISE EXCEPTION 'Wait for active privacy delivery attempts to finish'; END IF;
              WITH reset AS (
                UPDATE data.privacy_delivery_targets SET delivery_status='pending',attempt_count=0,next_attempt_at=CURRENT_TIMESTAMP,
                    active_attempt_id=NULL,lease_until=NULL,completed_at=NULL,receipt_key_id=NULL,last_failure_code=NULL
                WHERE product_type=p_product AND installation_key=p_installation AND (p_reason='restore_replay' OR delivery_status='needs_attention')
                RETURNING request_id
              ) SELECT COALESCE(array_agg(request_id),ARRAY[]::uuid[]),count(*)::integer INTO affected,changed FROM reset;
              UPDATE data.player_data_request_targets SET status='pending',completed_at=NULL
                WHERE product_type=p_product AND request_id=ANY(affected);
              UPDATE data.privacy_outbox SET delivery_status='pending',delivered_at=NULL
                WHERE target_product=p_product AND request_id=ANY(affected);
              UPDATE data.player_data_requests r SET status=CASE WHEN EXISTS(SELECT 1 FROM data.player_data_request_targets t
                WHERE t.request_id=r.request_id AND t.status='needs_attention') THEN 'needs_attention' ELSE 'processing' END,completed_at=NULL
                WHERE r.request_id=ANY(affected);
              INSERT INTO data.audit_log(actor_role,area,action,detail,target_type,target_id,reason,request_id,source)
                VALUES('operator','privacy','privacy_delivery_requeued',changed::text,'privacy_destination',p_product||':'||p_installation,p_reason,gen_random_uuid()::text,'privacy_delivery');
              RETURN changed;
            END; $$;
            REVOKE ALL ON FUNCTION data.requeue_privacy_delivery(text,text,text) FROM PUBLIC;
            COMMIT;
            """, connection);
        command.ExecuteNonQuery();
    }

    // A bounded scan catches older queued requests and newly provisioned installations. Missing destinations stay pending.
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var gate = new NpgsqlCommand("SELECT pg_advisory_xact_lock(593107,1)", connection, transaction))
            await gate.ExecuteNonQueryAsync(cancellationToken);
        await using (var expire = new NpgsqlCommand("""
            WITH expired AS (
                SELECT request_id,product_type,installation_key,active_attempt_id,attempt_count
                FROM data.privacy_delivery_targets WHERE delivery_status='in_flight' AND lease_until<=CURRENT_TIMESTAMP
                FOR UPDATE SKIP LOCKED
            ), released AS (
                UPDATE data.privacy_delivery_targets t SET delivery_status=CASE WHEN t.attempt_count>=@max THEN 'needs_attention' ELSE 'pending' END,
                    active_attempt_id=NULL,lease_until=NULL,last_failure_code='lease_expired',next_attempt_at=CURRENT_TIMESTAMP
                FROM expired e WHERE (t.request_id,t.product_type,t.installation_key)=(e.request_id,e.product_type,e.installation_key)
                RETURNING e.active_attempt_id
            )
            UPDATE data.privacy_delivery_attempts a SET finished_at=CURRENT_TIMESTAMP,outcome='lease_expired',result_code='lease_expired'
            FROM released r WHERE a.attempt_id=r.active_attempt_id AND a.outcome='in_flight'
            """, connection, transaction))
        {
            expire.Parameters.AddWithValue("max", MaximumAttempts);
            await expire.ExecuteNonQueryAsync(cancellationToken);
        }
        await using (var materialize = new NpgsqlCommand("""
            WITH scopes AS (
                SELECT 'player_profile'::text AS product_type,@profile::text AS installation_key
                UNION ALL
                SELECT product_type,installation_key FROM data.product_installations
                WHERE product_type='tournament' AND lifecycle_status<>'deleted'
            )
            INSERT INTO data.privacy_delivery_targets(request_id,product_type,installation_key)
            SELECT p.current_request_id,s.product_type,s.installation_key
            FROM data.player_data_preferences p CROSS JOIN scopes s
            WHERE p.is_opted_out AND p.current_request_id IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM data.privacy_delivery_targets t WHERE
                 (t.request_id,t.product_type,t.installation_key)=(p.current_request_id,s.product_type,s.installation_key))
            ORDER BY p.updated_at,p.current_request_id,s.product_type,s.installation_key LIMIT 200
            ON CONFLICT DO NOTHING
            """, connection, transaction))
        {
            materialize.Parameters.AddWithValue("profile", options.ProfileInstallationKey);
            await materialize.ExecuteNonQueryAsync(cancellationToken);
        }
        await RefreshSummariesAsync(connection, transaction, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    // Captures the configured route and receipt pin at claim time and writes evidence before leaving the database transaction.
    public async Task<PrivacyDeliveryClaim?> ClaimAsync(CancellationToken cancellationToken)
    {
        var attemptId = Guid.NewGuid();
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        PrivacyDeliveryClaim? claim = null;
        await using (var command = new NpgsqlCommand("""
            WITH due AS (
                SELECT t.request_id,t.product_type,t.installation_key
                FROM data.privacy_delivery_targets t JOIN data.privacy_delivery_destinations d USING(product_type,installation_key)
                WHERE t.delivery_status='pending' AND t.next_attempt_at<=CURRENT_TIMESTAMP AND t.attempt_count<@max
                    AND d.enabled AND d.revoked_at IS NULL AND d.valid_from<=CURRENT_TIMESTAMP AND d.valid_until>CURRENT_TIMESTAMP
                ORDER BY t.next_attempt_at,t.request_id,t.product_type,t.installation_key LIMIT 1 FOR UPDATE OF t SKIP LOCKED
            ), claimed AS (
                UPDATE data.privacy_delivery_targets t SET delivery_status='in_flight',attempt_count=t.attempt_count+1,
                    active_attempt_id=@attempt,lease_until=CURRENT_TIMESTAMP+INTERVAL '45 seconds'
                FROM due WHERE (t.request_id,t.product_type,t.installation_key)=(due.request_id,due.product_type,due.installation_key)
                RETURNING t.request_id,t.product_type,t.installation_key,t.attempt_count
            )
            SELECT c.request_id,r.person_id,c.product_type,c.installation_key,d.endpoint_url,d.receipt_key_id,d.receipt_public_key_pem,c.attempt_count
            FROM claimed c JOIN data.player_data_requests r USING(request_id)
            JOIN data.privacy_delivery_destinations d USING(product_type,installation_key)
            """, connection, transaction))
        {
            command.Parameters.AddWithValue("attempt", attemptId);
            command.Parameters.AddWithValue("max", MaximumAttempts);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
                claim = new(reader.GetGuid(0),reader.GetGuid(1),reader.GetString(2),reader.GetString(3),attemptId,
                    reader.GetString(4),reader.GetGuid(5),reader.GetString(6),reader.GetInt32(7));
        }
        if (claim is not null)
        {
            await using var record = new NpgsqlCommand("""
                INSERT INTO data.privacy_delivery_attempts(attempt_id,request_id,product_type,installation_key)
                VALUES(@attempt,@request,@product,@installation)
                """, connection, transaction);
            record.Parameters.AddWithValue("attempt", attemptId);
            record.Parameters.AddWithValue("request", claim.RequestId);
            record.Parameters.AddWithValue("product", claim.Product);
            record.Parameters.AddWithValue("installation", claim.Installation);
            await record.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return claim;
    }

    // Only the current lease may commit a verified receipt. Retries use new attempt IDs, and expired workers cannot overwrite them.
    public async Task RecordAsync(PrivacyDeliveryClaim claim, PrivacyAttemptOutcome outcome, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using (var gate = new NpgsqlCommand("SELECT pg_advisory_xact_lock(593107,1)", connection, transaction))
            await gate.ExecuteNonQueryAsync(cancellationToken);
        string? status;
        await using (var update = new NpgsqlCommand("""
            UPDATE data.privacy_delivery_targets t SET
                delivery_status=CASE WHEN @completed THEN 'completed' WHEN NOT @retryable OR attempt_count>=@max THEN 'needs_attention' ELSE 'pending' END,
                completed_at=CASE WHEN @completed THEN CURRENT_TIMESTAMP ELSE NULL END,
                receipt_key_id=CASE WHEN @completed THEN @key ELSE NULL END,
                next_attempt_at=CURRENT_TIMESTAMP+make_interval(secs=>LEAST(1800,5*power(2,LEAST(attempt_count-1,9)))::int),
                active_attempt_id=NULL,lease_until=NULL,last_failure_code=CASE WHEN @completed THEN NULL ELSE @code END
            WHERE active_attempt_id=@attempt AND delivery_status='in_flight' AND lease_until>CURRENT_TIMESTAMP
              AND (NOT @completed OR EXISTS(SELECT 1 FROM data.privacy_delivery_destinations d
                WHERE d.product_type=t.product_type AND d.installation_key=t.installation_key AND d.enabled AND d.revoked_at IS NULL
                    AND d.receipt_key_id=@key AND d.receipt_public_key_pem=@pem AND d.valid_until>CURRENT_TIMESTAMP AND d.valid_from<=CURRENT_TIMESTAMP))
            RETURNING delivery_status
            """, connection, transaction))
        {
            update.Parameters.AddWithValue("completed", outcome.Completed);
            update.Parameters.AddWithValue("retryable", outcome.Retryable);
            update.Parameters.AddWithValue("key", claim.ReceiptKeyId);
            update.Parameters.AddWithValue("pem", claim.ReceiptPublicKeyPem);
            update.Parameters.AddWithValue("code", outcome.Code);
            update.Parameters.AddWithValue("attempt", claim.AttemptId);
            update.Parameters.AddWithValue("max", MaximumAttempts);
            status = await update.ExecuteScalarAsync(cancellationToken) as string;
        }
        if (status is not null)
        {
            await using var record = new NpgsqlCommand("""
                UPDATE data.privacy_delivery_attempts SET outcome=@outcome,finished_at=CURRENT_TIMESTAMP,
                    http_status=@http,result_code=@code,receipt_key_id=CASE WHEN @completed THEN @key ELSE NULL END
                WHERE attempt_id=@attempt AND outcome='in_flight'
                """, connection, transaction);
            record.Parameters.AddWithValue("outcome", status == "pending" ? "retry" : status);
            record.Parameters.Add("http", NpgsqlDbType.Integer).Value = (object?)outcome.HttpStatus ?? DBNull.Value;
            record.Parameters.AddWithValue("code", outcome.Code);
            record.Parameters.AddWithValue("completed", outcome.Completed);
            record.Parameters.AddWithValue("key", claim.ReceiptKeyId);
            record.Parameters.AddWithValue("attempt", claim.AttemptId);
            await record.ExecuteNonQueryAsync(cancellationToken);
        }
        await RefreshSummariesAsync(connection, transaction, cancellationToken,claim.RequestId);
        await transaction.CommitAsync(cancellationToken);
    }

    // Completion requires every known installation and every durable target acknowledgement, never just a successful POST.
    private async Task RefreshSummariesAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancellationToken,Guid? requestId=null)
    {
        await using var command = new NpgsqlCommand("""
            WITH summary AS (
                SELECT p.request_id,p.product_type,
                    CASE WHEN EXISTS(SELECT 1 FROM data.privacy_delivery_targets t WHERE t.request_id=p.request_id AND t.product_type=p.product_type AND t.delivery_status='needs_attention')
                        THEN 'needs_attention'
                    WHEN NOT EXISTS(SELECT 1 FROM data.privacy_delivery_targets t WHERE t.request_id=p.request_id AND t.product_type=p.product_type)
                        OR EXISTS(SELECT 1 FROM data.privacy_delivery_targets t WHERE t.request_id=p.request_id AND t.product_type=p.product_type AND t.delivery_status<>'completed')
                        OR (p.product_type='tournament' AND EXISTS(
                            SELECT 1 FROM data.product_installations i WHERE i.product_type='tournament' AND i.lifecycle_status<>'deleted'
                             AND NOT EXISTS(SELECT 1 FROM data.privacy_delivery_targets t WHERE t.request_id=p.request_id AND t.product_type='tournament' AND t.installation_key=i.installation_key)))
                        OR (p.product_type='player_profile' AND NOT EXISTS(
                            SELECT 1 FROM data.privacy_delivery_targets t WHERE t.request_id=p.request_id AND t.product_type='player_profile' AND t.installation_key=@profile))
                        THEN 'pending' ELSE 'completed' END AS status
                FROM data.player_data_request_targets p WHERE p.product_type IN ('tournament','player_profile')
                    AND (@request IS NULL OR p.request_id=@request)
            )
            UPDATE data.player_data_request_targets p SET status=s.status,
                completed_at=CASE WHEN s.status='completed' THEN COALESCE(p.completed_at,CURRENT_TIMESTAMP) ELSE NULL END
            FROM summary s WHERE (p.request_id,p.product_type)=(s.request_id,s.product_type) AND p.status<>s.status;
            WITH outbox_summary AS (
                SELECT p.request_id,p.product_type,p.status,
                    (SELECT count(*)::integer FROM data.privacy_delivery_attempts a WHERE a.request_id=p.request_id AND a.product_type=p.product_type) AS attempts
                FROM data.player_data_request_targets p WHERE p.product_type IN ('tournament','player_profile')
                    AND (@request IS NULL OR p.request_id=@request)
            )
            UPDATE data.privacy_outbox o SET delivery_status=CASE WHEN p.status='completed' THEN 'delivered' ELSE p.status END,
                delivered_at=CASE WHEN p.status='completed' THEN COALESCE(o.delivered_at,CURRENT_TIMESTAMP) ELSE NULL END,attempt_count=p.attempts
            FROM outbox_summary p WHERE o.request_id=p.request_id AND o.target_product=p.product_type
                AND (o.delivery_status<>CASE WHEN p.status='completed' THEN 'delivered' ELSE p.status END OR o.attempt_count<>p.attempts);
            WITH rollup AS (
                SELECT request_id,CASE WHEN count(*)=3 AND bool_and(status='completed') THEN 'completed'
                    WHEN bool_or(status='needs_attention') THEN 'needs_attention' ELSE 'processing' END AS status
                FROM data.player_data_request_targets WHERE @request IS NULL OR request_id=@request GROUP BY request_id
            )
            UPDATE data.player_data_requests r SET status=s.status,
                completed_at=CASE WHEN s.status='completed' THEN COALESCE(r.completed_at,CURRENT_TIMESTAMP) ELSE NULL END
            FROM rollup s WHERE r.request_id=s.request_id AND r.status<>s.status;
            """, connection, transaction);
        command.Parameters.AddWithValue("profile", options.ProfileInstallationKey);
        command.Parameters.Add("request",NpgsqlDbType.Uuid).Value=(object?)requestId??DBNull.Value;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    // Aggregated operational visibility contains no person, request, token or destination identifier.
    public async Task<PrivacyDeliveryStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("""
            SELECT count(*) FILTER(WHERE t.delivery_status='pending'),count(*) FILTER(WHERE t.delivery_status='in_flight'),
                count(*) FILTER(WHERE t.delivery_status='completed'),count(*) FILTER(WHERE t.delivery_status='needs_attention'),
                count(*) FILTER(WHERE t.delivery_status='pending' AND
                    (d.installation_key IS NULL OR NOT d.enabled OR d.revoked_at IS NOT NULL OR d.valid_from>CURRENT_TIMESTAMP OR d.valid_until<=CURRENT_TIMESTAMP))
                +(SELECT count(*) FROM data.player_data_request_targets p
                    WHERE p.product_type='tournament' AND p.status<>'completed' AND NOT EXISTS(
                      SELECT 1 FROM data.privacy_delivery_targets x WHERE x.request_id=p.request_id AND x.product_type=p.product_type)),
                (SELECT count(*) FROM data.player_data_request_targets WHERE product_type='league' AND status<>'completed')
            FROM data.privacy_delivery_targets t LEFT JOIN data.privacy_delivery_destinations d USING(product_type,installation_key)
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);
        return new(reader.GetInt64(0),reader.GetInt64(1),reader.GetInt64(2),reader.GetInt64(3),reader.GetInt64(4),reader.GetInt64(5));
    }
}
