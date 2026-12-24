using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace PocketRankingsAccount.Services;

// Readiness proves that the isolated Account schema remains reachable after startup.
public sealed class AccountReadinessCheck(IConfiguration configuration) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = new NpgsqlConnection(configuration.GetConnectionString("PostgresDatabase"));
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand("""
                SELECT to_regclass('idn.people') IS NOT NULL
                    AND to_regclass('secu.person_sessions') IS NOT NULL
                    AND to_regclass('data.product_installations') IS NOT NULL
                    AND to_regclass('data.organizer_access_keys') IS NOT NULL
                    AND to_regclass('data.privacy_delivery_targets') IS NOT NULL
                    AND to_regclass('data.privacy_delivery_attempts') IS NOT NULL
                    AND to_regclass('billing.orders') IS NOT NULL
                    AND to_regclass('billing.provisioning_jobs') IS NOT NULL
                    AND to_regclass('billing.provisioning_nonces') IS NOT NULL
                """, connection) { CommandTimeout = 2 };
            return await command.ExecuteScalarAsync(cancellationToken) is true
                ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("Account schema unavailable.");
        }
        catch (Exception exception) when (exception is NpgsqlException or TimeoutException or OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("Account database unavailable.");
        }
    }
}
