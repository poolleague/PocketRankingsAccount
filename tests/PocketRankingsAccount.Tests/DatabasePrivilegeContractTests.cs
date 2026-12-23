using Xunit;

namespace PocketRankingsAccount.Tests;

public sealed class DatabasePrivilegeContractTests
{
    private static string Root()
    {
        var path = new DirectoryInfo(AppContext.BaseDirectory);
        while (path is not null && !File.Exists(Path.Combine(path.FullName,"docker-compose.production.yml"))) path=path.Parent;
        return path?.FullName ?? throw new InvalidOperationException("Product repository root unavailable.");
    }

    [Fact]
    public void RuntimeDoesNotMountMigrationOrBootstrapSecrets()
    {
        var compose=File.ReadAllText(Path.Combine(Root(),"docker-compose.production.yml"));
        var start=compose.IndexOf("  pocketrankingsaccount:",StringComparison.Ordinal);
        Assert.True(start>=0);
        var runtime=compose[start..];
        Assert.Contains("condition: service_completed_successfully",runtime);
        Assert.Contains("pg_isready -h 127.0.0.1",compose);
        Assert.Contains("pg_isready -q -h",File.ReadAllText(Path.Combine(Root(),"deployment","postgres","bootstrap.sh")));
        Assert.DoesNotContain("secrets/migration",runtime);
        Assert.DoesNotContain("secrets/postgres",runtime);
        Assert.Contains("database-private, app-ingress",runtime);
    }

    [Fact]
    public void BootstrapTransfersOnlyProductObjectsAndRejectsUnexpectedOwners()
    {
        var sql=File.ReadAllText(Path.Combine(Root(),"deployment","postgres","roles.sql"));
        Assert.Contains("Unexpected schema owner",sql);
        Assert.Contains("Unexpected relation owner",sql);
        Assert.Contains("NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS",sql);
        Assert.DoesNotContain("REASSIGN OWNED",sql);
        Assert.Contains("REVOKE ALL ON DATABASE",sql);
        Assert.Contains("REVOKE CONNECT,TEMPORARY ON DATABASE postgres,template1",sql);
    }

    [Fact]
    public void RuntimeContractRequiresRestrictedRoleAndReadOnlyReleaseMarker()
    {
        var code=File.ReadAllText(Path.Combine(Root(),"src","PocketRankingsAccount","Services","DatabaseRoleSecurity.cs"));
        Assert.Contains("NOT r.rolsuper",code);
        Assert.Contains("session_user=current_user",code);
        Assert.Contains("d.datname<>current_database()",code);
        Assert.Contains("NOT r.rolbypassrls",code);
        Assert.Contains("pg_auth_members",code);
        Assert.Contains("NOT has_database_privilege(current_user,current_database(),'CREATE')",code);
        Assert.Contains("NOT has_database_privilege(current_user,current_database(),'TEMPORARY')",code);
        Assert.Contains("GRANT SELECT ON pr_deployment.schema_contract",code);
        Assert.DoesNotContain("GRANT ALL",code);
        Assert.DoesNotContain("GRANT TRUNCATE",code);
    }

    [Fact]
    public void MigrationEntryPointExistsBeforeWebHosting()
    {
        var code=File.ReadAllText(Path.Combine(Root(),"src","PocketRankingsAccount","Program.cs"));
        Assert.Contains("--migrate-database",code);
        Assert.True(code.IndexOf("MigrateAsync",StringComparison.Ordinal)<code.IndexOf("WebApplication.CreateBuilder",StringComparison.Ordinal));
        Assert.Contains("VerifyRuntimeAsync",code);
    }
}
