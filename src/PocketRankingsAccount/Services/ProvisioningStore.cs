using Npgsql;
using PocketRankingsAccount.Models;

namespace PocketRankingsAccount.Services;

public sealed partial class BillingStore
{
    private const int ProvisioningAttempts = 5;

    // Expired nonces remain harmless until a bounded authenticated cleanup pass.
    public async Task<bool> AcceptProvisioningNonceAsync(Guid nonce, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await Execute(connection, transaction, """
            DELETE FROM billing.provisioning_nonces WHERE nonce IN
                (SELECT nonce FROM billing.provisioning_nonces WHERE expires_at<=now() ORDER BY expires_at LIMIT 64)
            """, cancellationToken);
        var added = await Execute(connection, transaction, """
            INSERT INTO billing.provisioning_nonces(nonce,expires_at) VALUES(@nonce,now()+interval '2 minutes')
            ON CONFLICT DO NOTHING
            """, cancellationToken, ("nonce", nonce));
        await transaction.CommitAsync(cancellationToken);
        return added == 1;
    }

    // Lock the billing order first, in the same order as payment and cancellation transitions.
    public async Task<ProvisioningClaim?> ClaimProvisioningAsync(CancellationToken cancellationToken)
    {
        if (!provisioning.Enabled) return null;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        Guid id;
        string slug;
        string status;
        int attempts;
        await using (var select = Command(connection, transaction, """
            SELECT o.id,o.slug,j.status,j.execution_attempts
            FROM billing.orders o JOIN billing.provisioning_jobs j ON j.order_id=o.id
              JOIN billing.managed_installations m ON m.order_id=o.id
              JOIN data.product_installations i ON i.installation_id=m.installation_id
            WHERE o.provider='fixture' AND j.retry_at<=now() AND (j.lease_until IS NULL OR j.lease_until<=now())
              AND ((j.status IN ('queued','dry_run_complete','installing') AND o.status='active' AND o.paid_until>now()
                    AND i.lifecycle_status IN ('provisioning_queued','infrastructure_created','migrating','validating'))
                OR (j.status='suspending' AND i.lifecycle_status IN ('retention_61_days','deletion_due')))
            ORDER BY (j.status='suspending') DESC,j.retry_at,o.id LIMIT 1 FOR UPDATE OF o SKIP LOCKED
            """))
        await using (var reader = await select.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken)) return null;
            id = reader.GetGuid(0);
            slug = reader.GetString(1);
            status = reader.GetString(2);
            attempts = reader.GetInt32(3);
        }
        if (!BillingOptions.ValidSlug(slug) || attempts >= ProvisioningAttempts)
        {
            await Execute(connection, transaction, """
                UPDATE billing.provisioning_jobs SET status='attention',lease_hash=NULL,lease_until=NULL,
                    failure_code='lease_exhausted',updated_at=now() WHERE order_id=@id
                """, cancellationToken, ("id", id));
            await Audit(connection, transaction, null, "system", "provisioning_attention", id, "Host lease attempts exhausted", cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return null;
        }
        var lease = ProvisioningOptions.NewLease();
        var expires = (DateTime)(await Scalar(connection, transaction, """
            UPDATE billing.provisioning_jobs SET status=@status,lease_hash=@hash,lease_until=now()+interval '5 minutes',
                execution_attempts=execution_attempts+1,updated_at=now() WHERE order_id=@id RETURNING lease_until
            """, cancellationToken, ("id", id), ("hash", ProvisioningOptions.LeaseHash(lease)),
            ("status", status == "suspending" ? status : "installing")))!;
        await Audit(connection, transaction, null, "system", "provisioning_claimed", id,
            status == "suspending" ? "Host suspension leased" : "Host installation leased", cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(id, slug, status == "suspending" ? "suspend" : "install", provisioning.Origin(slug),
            provisioning.ImageId, lease, new DateTimeOffset(expires, TimeSpan.Zero));
    }

    // A lost or superseded lease cannot publish, extend or suspend a different installation.
    public async Task<bool> ReportProvisioningAsync(ProvisioningReport report, CancellationToken cancellationToken)
    {
        if (!provisioning.Enabled || !ProvisioningOptions.ValidReport(report)) return false;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var order = await Order(connection, transaction, report.Installation, true, false, cancellationToken);
        if (order is null || order.Provider != "fixture") return false;
        var hash = ProvisioningOptions.LeaseHash(report.Lease!);
        var attempt = await Scalar(connection, transaction, """
            SELECT execution_attempts FROM billing.provisioning_jobs
            WHERE order_id=@id AND status IN ('installing','suspending') AND lease_hash=@hash AND lease_until>now() FOR UPDATE
            """, cancellationToken, ("id", order.Id), ("hash", hash));
        if (attempt is not int attempts) return false;

        if (report.Step == "check")
        {
            if (order.ProvisioningStatus == "installing" && (order.Status != "active" || order.PaidUntil <= DateTimeOffset.UtcNow))
                return false;
            await Execute(connection, transaction, """
                UPDATE billing.provisioning_jobs SET lease_until=now()+interval '5 minutes',updated_at=now()
                WHERE order_id=@id
                """, cancellationToken, ("id", order.Id));
        }
        else if (report.Step == "fault")
        {
            await Execute(connection, transaction, """
                UPDATE billing.provisioning_jobs SET status=CASE WHEN @exhausted THEN 'attention' ELSE status END,
                    failure_code=@failure,lease_hash=NULL,lease_until=NULL,
                    retry_at=now()+make_interval(secs=>@seconds),updated_at=now() WHERE order_id=@id
                """, cancellationToken, ("id", order.Id), ("failure", report.Failure),
                ("seconds", 15 * (1 << Math.Min(attempts - 1, 4))), ("exhausted", attempts >= ProvisioningAttempts));
            await Audit(connection, transaction, null, "system", "provisioning_fault", order.Id, report.Failure!, cancellationToken);
        }
        else if (report.Step == "retained")
        {
            if (order.ProvisioningStatus != "suspending" || order.Status == "active") return false;
            await CompleteHostJob(connection, transaction, order.Id, "retained", report.BackupSha256, cancellationToken);
        }
        else
        {
            // PostgreSQL rechecks the paid window and step ordering even if payment changed after the executor's last request.
            if (await Scalar(connection, transaction, """
                SELECT billing.advance_host_installation(@id,@hash,@step,CAST(@origin AS text),CAST(@key AS uuid),CAST(@pem AS text))
                """, cancellationToken, ("id", order.Id), ("hash", hash), ("step", report.Step),
                ("origin", report.Step == "ready" ? provisioning.Origin(order.Slug) : null),
                ("key", report.OrganizerKeyId), ("pem", report.OrganizerPublicKey)) is not true) return false;
            if (report.Step == "ready")
                await CompleteHostJob(connection, transaction, order.Id, "ready", report.BackupSha256, cancellationToken);
            else
                await Execute(connection, transaction, """
                    UPDATE billing.provisioning_jobs SET lease_until=now()+interval '5 minutes',updated_at=now()
                    WHERE order_id=@id
                    """, cancellationToken, ("id", order.Id));
        }
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    // The normal reverse proxy never needs provider references or Account user details.
    public async Task<bool> ProvisionedRouteAllowedAsync(Guid id, CancellationToken cancellationToken)
    {
        if (!provisioning.Enabled) return false;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        return await Scalar(connection, null, """
            SELECT EXISTS(SELECT 1 FROM billing.orders o JOIN billing.provisioning_jobs j ON j.order_id=o.id
            JOIN billing.managed_installations m ON m.order_id=o.id
            JOIN data.product_installations i ON i.installation_id=m.installation_id
            WHERE o.id=@id AND o.provider='fixture' AND o.status='active' AND o.paid_until>now()
                AND j.status='ready' AND i.lifecycle_status='ready' AND i.owner_person_id=o.owner_person_id)
            """, cancellationToken, ("id", id)) is true;
    }

    // Only a password-confirmed administrator can restart an exhausted job, with its original scope.
    public async Task<bool> RetryProvisioningAsync(Guid admin, Guid orderId, CancellationToken cancellationToken)
    {
        if (!provisioning.Enabled || !options.IsAdmin(admin)) return false;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var order = await Order(connection, transaction, orderId, true, false, cancellationToken);
        if (order is null || order.Provider != "fixture" || order.ProvisioningStatus != "attention") return false;
        var changed = await Execute(connection, transaction, """
            UPDATE billing.provisioning_jobs j SET status=CASE WHEN @install THEN 'installing' ELSE 'suspending' END,
                execution_attempts=0,retry_at=now(),lease_until=NULL,lease_hash=NULL,failure_code='',updated_at=now()
            FROM billing.managed_installations m JOIN data.product_installations i ON i.installation_id=m.installation_id
            WHERE j.order_id=@id AND j.order_id=m.order_id AND j.status='attention'
                AND ((@install AND i.lifecycle_status IN ('provisioning_queued','infrastructure_created','migrating','validating'))
                    OR (NOT @install AND i.lifecycle_status IN ('retention_61_days','deletion_due')))
            """, cancellationToken, ("id", orderId), ("install", order.Status == "active" && order.PaidUntil > DateTimeOffset.UtcNow));
        if (changed != 1) return false;
        await Audit(connection, transaction, admin, "billing_admin", "provisioning_retry", orderId,
            "Administrator confirmed host retry", cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private static async Task CompleteHostJob(NpgsqlConnection connection, NpgsqlTransaction transaction, Guid id,
        string status, string? backup, CancellationToken cancellationToken)
    {
        await Execute(connection, transaction, """
            UPDATE billing.provisioning_jobs SET status=@status,backup_sha256=COALESCE(CAST(@backup AS text),backup_sha256),
                lease_hash=NULL,lease_until=NULL,failure_code='',updated_at=now() WHERE order_id=@id
            """, cancellationToken, ("id", id), ("status", status), ("backup", backup));
        await Audit(connection, transaction, null, "system", "provisioning_" + status, id,
            status == "ready" ? "Isolated host and protected backup validated" : "Host route suspended and resources retained",
            cancellationToken);
    }
}
