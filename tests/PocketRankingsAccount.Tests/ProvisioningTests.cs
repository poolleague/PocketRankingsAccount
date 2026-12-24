using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using PocketRankingsAccount.Models;
using PocketRankingsAccount.Services;
using Xunit;

namespace PocketRankingsAccount.Tests;

public sealed class ProvisioningTests
{
    private static readonly byte[] ExecutorKey = Enumerable.Repeat((byte)23, 32).ToArray();
    private static readonly byte[] RouteKey = Enumerable.Repeat((byte)42, 32).ToArray();

    [Fact]
    public void DefaultsToDisabled()
    {
        var config = new ConfigurationBuilder().Build();
        Assert.False(Options(config).Enabled);
    }

    [Theory]
    [InlineData("Provisioning:PrivateHost", "account.provision.example.test")]
    [InlineData("Provisioning:PrivateHost", "private.pocketrankings.com")]
    [InlineData("Provisioning:ImageId", "tournament:latest")]
    [InlineData("TournamentCatalog:PublicPort", "443")]
    [InlineData("OrganizerAccess:Enabled", "false")]
    [InlineData("Billing:Mode", "disabled")]
    public void RefusesMismatchedFixtureConfiguration(string key, string value) =>
        Assert.Throws<InvalidOperationException>(() => Options(Config(key, value)));

    [Fact]
    public void SignedRequestBindsOperationTimeNonceAndExactBody()
    {
        var options = Options(Config());
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var timestamp = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var id = Guid.NewGuid();
        var body = "{}"u8.ToArray();
        var signature = Sign("report", timestamp, id.ToString("D"), body);
        Assert.True(options.Authenticate("report", timestamp, id.ToString("D"), signature, body, now, out var nonce));
        Assert.Equal(id, nonce);
        Assert.False(options.Authenticate("report", timestamp, id.ToString("D"), signature, body, now.AddSeconds(31), out _));
        Assert.False(options.Authenticate("report", timestamp, id.ToString("D"), signature, "[]"u8, now, out _));
        Assert.False(options.Authenticate("claim", timestamp, id.ToString("D"), signature, body, now, out _));
        Assert.False(options.Authenticate("report", timestamp, Guid.NewGuid().ToString("D"), signature, body, now, out _));
    }

    [Fact]
    public void RouteCredentialCannotAuthenticateAnExecutorRequest()
    {
        var options = Options(Config());
        Assert.True(options.AuthenticateRoute(Convert.ToBase64String(RouteKey)));
        Assert.False(options.AuthenticateRoute(Convert.ToBase64String(ExecutorKey)));
        Assert.Throws<InvalidOperationException>(() => Options(Config("Provisioning:RouteKey", Convert.ToBase64String(ExecutorKey))));
    }

    [Fact]
    public void CompletionRequiresPublicKeyAndBackupChecksum()
    {
        using var rsa = RSA.Create(2048);
        var report = new ProvisioningReport(Guid.NewGuid(), ProvisioningOptions.NewLease(), "ready", null,
            Guid.NewGuid(), rsa.ExportSubjectPublicKeyInfoPem(), new string('a', 64));
        Assert.True(ProvisioningOptions.ValidReport(report));
        Assert.False(ProvisioningOptions.ValidReport(report with { OrganizerPublicKey = rsa.ExportRSAPrivateKeyPem() }));
        Assert.False(ProvisioningOptions.ValidReport(report with { BackupSha256 = null }));
        Assert.False(ProvisioningOptions.ValidReport(report with { Step = "retained" }));
        Assert.False(ProvisioningOptions.ValidReport(report with { Lease = "-" }));
        Assert.True(ProvisioningOptions.ValidReport(report with { Step = "fault", Failure = "capacity",
            OrganizerKeyId = null, OrganizerPublicKey = null, BackupSha256 = null }));
        Assert.False(ProvisioningOptions.ValidReport(report with { Step = "fault", Failure = "arbitrary status" }));
    }

    [Fact]
    public void CanonicalOriginAndLeaseAreExact()
    {
        Assert.Equal("https://north-table.tournament.provision.example.test:55460", Options(Config()).Origin("north-table"));
        var original = ProvisioningOptions.NewLease();
        Assert.Equal(64, original.Length);
        Assert.NotEqual(original, ProvisioningOptions.LeaseHash(original));
        Assert.NotEqual(original, ProvisioningOptions.NewLease());
    }

    private static string Sign(string operation, string timestamp, string nonce, byte[] body)
    {
        var digest = Convert.ToHexStringLower(SHA256.HashData(body));
        return Convert.ToHexStringLower(HMACSHA256.HashData(ExecutorKey,
            Encoding.UTF8.GetBytes($"pr-provision-v1\n{operation}\n{timestamp}\n{nonce}\n{digest}")));
    }

    private static ProvisioningOptions Options(IConfiguration config)
    {
        var billing = new BillingOptions(config, new SandboxHost());
        return new ProvisioningOptions(config, billing, new TournamentCatalogOptions(config));
    }

    private static IConfiguration Config(string? key = null, string? value = null)
    {
        var items = new Dictionary<string, string?>
        {
            ["Billing:Mode"] = "fixture",
            ["Billing:TournamentDomain"] = "tournament.provision.example.test",
            ["Billing:ReferenceKey"] = Convert.ToBase64String(new byte[32]),
            ["Account:PublicOrigin"] = "https://account.provision.example.test:55460",
            ["AllowedHosts"] = "account.provision.example.test;private.provision.example.test",
            ["OrganizerAccess:Enabled"] = "true",
            ["OrganizerAccess:PrivateHost"] = "private.provision.example.test",
            ["TournamentCatalog:Enabled"] = "true",
            ["TournamentCatalog:PublicDomain"] = "tournament.provision.example.test",
            ["TournamentCatalog:PublicPort"] = "55460",
            ["Provisioning:Enabled"] = "true",
            ["Provisioning:PrivateHost"] = "private.provision.example.test",
            ["Provisioning:PublicPort"] = "55460",
            ["Provisioning:ImageId"] = "sha256:" + new string('5', 64),
            ["Provisioning:ExecutorKey"] = Convert.ToBase64String(ExecutorKey),
            ["Provisioning:RouteKey"] = Convert.ToBase64String(RouteKey)
        };
        if (key is not null) items[key] = value;
        return new ConfigurationBuilder().AddInMemoryCollection(items).Build();
    }

    private sealed class SandboxHost : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "Account";
        public string ContentRootPath { get; set; } = "";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
