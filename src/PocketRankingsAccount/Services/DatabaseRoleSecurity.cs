using Npgsql;

namespace PocketRankingsAccount.Services;

// The migration container owns schema changes. The normal application must use the independently provisioned runtime role.
internal static class DatabaseRoleSecurity
{
    internal const string RuntimeRole = "pocketrankings_runtime";
    internal const string MigrationRole = "pocketrankings_migrator";
    internal const string Version = "0.13.0";
    private const string Product = "PocketRankingsAccount";

    // Only the one-shot migration command mounts this file. Runtime never receives a schema-owner connection.
    internal static async Task MigrateAsync(Func<string, Task> applySchema)
    {
        var path = "/run/secrets/pocketrankings/migration/connection";
        var connectionString = new NpgsqlConnectionStringBuilder(await File.ReadAllTextAsync(path)) { Pooling = false }.ConnectionString;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await RequireRoleAsync(connection, MigrationRole);
        await using (var lockCommand = new NpgsqlCommand("SELECT pg_advisory_lock(593108,1)", connection))
            await lockCommand.ExecuteNonQueryAsync();
        await applySchema(connectionString);

        // Reset the application grants deliberately each release, then publish the exact schema contract only on success.
        await using var transaction = await connection.BeginTransactionAsync();
        await using var grant = new NpgsqlCommand("""
            CREATE SCHEMA IF NOT EXISTS pr_deployment;
            CREATE TABLE IF NOT EXISTS pr_deployment.schema_contract (
                product text PRIMARY KEY, version text NOT NULL, migrated_at timestamptz NOT NULL DEFAULT CURRENT_TIMESTAMP
            );
            REVOKE ALL ON SCHEMA idn,secu,comm,data,billing,pr_deployment FROM PUBLIC,pocketrankings_runtime;
            REVOKE ALL ON ALL TABLES IN SCHEMA idn,secu,comm,data,billing,pr_deployment FROM PUBLIC,pocketrankings_runtime;
            -- Column-level grants are independent of table-level ACLs; remove both before granting this release's exact set.
            DO $$
            DECLARE item record;
            BEGIN
              FOR item IN SELECT n.nspname,c.relname,string_agg(quote_ident(a.attname),',' ORDER BY a.attnum) AS columns
                          FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                          JOIN pg_attribute a ON a.attrelid=c.oid AND a.attnum>0 AND NOT a.attisdropped
                          WHERE n.nspname IN ('idn','secu','comm','data','billing','pr_deployment') AND c.relkind IN ('r','p','v','m','f')
                          GROUP BY n.nspname,c.relname
              LOOP
                EXECUTE format('REVOKE ALL PRIVILEGES (%s) ON TABLE %I.%I FROM PUBLIC,pocketrankings_runtime',item.columns,item.nspname,item.relname);
              END LOOP;
            END $$;
            REVOKE ALL ON ALL SEQUENCES IN SCHEMA idn,secu,comm,data,billing FROM PUBLIC,pocketrankings_runtime;
            REVOKE ALL ON ALL FUNCTIONS IN SCHEMA idn,secu,comm,data,billing FROM PUBLIC,pocketrankings_runtime;
            GRANT USAGE ON SCHEMA idn,secu,comm,data,billing,pr_deployment TO pocketrankings_runtime;
            GRANT SELECT ON ALL TABLES IN SCHEMA idn,secu,comm,data,billing TO pocketrankings_runtime;
            GRANT USAGE ON ALL SEQUENCES IN SCHEMA idn,secu,comm,data,billing TO pocketrankings_runtime;
            GRANT INSERT, UPDATE ON idn.people,idn.entitlements,idn.issued_identity_tokens,secu.person_credentials,secu.person_sessions,secu.person_email_contacts,secu.one_time_tokens,secu.abuse_windows,comm.outbound_messages,data.player_data_preferences,data.player_data_requests,data.player_data_request_targets,data.privacy_outbox,data.privacy_delivery_targets,data.privacy_delivery_attempts TO pocketrankings_runtime;
            GRANT INSERT ON data.audit_log,comm.delivery_attempts TO pocketrankings_runtime;
            GRANT DELETE ON secu.abuse_windows TO pocketrankings_runtime;
            GRANT UPDATE(catalog_listed,catalog_display_name,updated_at) ON data.product_installations TO pocketrankings_runtime;
            GRANT INSERT ON billing.events TO pocketrankings_runtime;
            GRANT INSERT,DELETE ON billing.provisioning_nonces TO pocketrankings_runtime;
            GRANT EXECUTE ON FUNCTION billing.advance_host_installation(uuid,text,text,text,uuid,text) TO pocketrankings_runtime;
            GRANT EXECUTE ON FUNCTION billing.create_installation(uuid),billing.transition_installation(uuid,text,text,text,timestamptz) TO pocketrankings_runtime;
            GRANT INSERT,UPDATE ON billing.orders,billing.coupons,billing.invoices,billing.refunds,billing.provisioning_jobs TO pocketrankings_runtime;
            GRANT SELECT ON pr_deployment.schema_contract TO pocketrankings_runtime;
            INSERT INTO pr_deployment.schema_contract(product,version) VALUES (@product,@version)
            ON CONFLICT(product) DO UPDATE SET version=EXCLUDED.version,migrated_at=CURRENT_TIMESTAMP;
            """, connection, transaction);
        grant.Parameters.AddWithValue("product", Product);
        grant.Parameters.AddWithValue("version", Version);
        await grant.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
        Console.WriteLine("Database migration and runtime grants completed.");
    }

    // Refuse an owner, superuser, role membership, DDL rights or a missing/wrong release contract before accepting traffic.
    internal static async Task VerifyRuntimeAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await RequireRoleAsync(connection, RuntimeRole);
        await using var command = new NpgsqlCommand("""
            SELECT version=@version
                AND NOT has_database_privilege(current_user,current_database(),'CREATE')
                AND NOT has_database_privilege(current_user,current_database(),'TEMPORARY')
                AND NOT EXISTS (SELECT 1 FROM pg_database d
                    WHERE d.datallowconn AND d.datname<>current_database()
                      AND has_database_privilege(current_user,d.oid,'CONNECT'))
                AND NOT EXISTS (SELECT 1 FROM pg_namespace n WHERE (has_schema_privilege(current_user,n.oid,'CREATE')
                         OR n.nspowner=(SELECT oid FROM pg_roles WHERE rolname=current_user)))
                AND NOT EXISTS (SELECT 1 FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                    WHERE c.relowner=(SELECT oid FROM pg_roles WHERE rolname=current_user))
                AND NOT has_table_privilege(current_user,'pr_deployment.schema_contract','INSERT,UPDATE,DELETE,TRUNCATE')
            FROM pr_deployment.schema_contract WHERE product=@product
            """, connection);
        command.Parameters.AddWithValue("product", Product);
        command.Parameters.AddWithValue("version", Version);
        if (await command.ExecuteScalarAsync() is not true)
            throw new InvalidOperationException("Database runtime privilege or release contract verification failed.");
    }

    private static async Task RequireRoleAsync(NpgsqlConnection connection, string role)
    {
        await using var command = new NpgsqlCommand("""
            SELECT current_user=@role AND session_user=current_user AND NOT r.rolsuper AND NOT r.rolcreatedb AND NOT r.rolcreaterole
                AND NOT r.rolreplication AND NOT r.rolbypassrls AND NOT r.rolinherit
                AND NOT EXISTS (SELECT 1 FROM pg_auth_members m WHERE m.member=r.oid)
                AND EXISTS(SELECT 1 FROM pg_database d JOIN pg_roles owner ON owner.oid=d.datdba
                    WHERE d.datname=current_database() AND owner.rolname='pocketrankings_migrator')
            FROM pg_roles r WHERE r.rolname=current_user
            """, connection);
        command.Parameters.AddWithValue("role", role);
        if (await command.ExecuteScalarAsync() is not true)
            throw new InvalidOperationException("Database role separation is required.");
    }
}
