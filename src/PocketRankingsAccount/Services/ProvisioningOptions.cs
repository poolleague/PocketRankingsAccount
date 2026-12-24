using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using PocketRankingsAccount.Models;

namespace PocketRankingsAccount.Services;

// Activates only the fictional installation executor on a distinct private gateway.
public sealed class ProvisioningOptions
{
    public bool Enabled { get; }
    public string PrivateHost { get; } = "";
    public string ImageId { get; } = "";
    public int PublicPort { get; } = 443;
    private readonly byte[] executorKey = [];
    private readonly byte[] routeKey = [];
    private readonly string domain = "";

    public ProvisioningOptions(IConfiguration configuration, BillingOptions billing, TournamentCatalogOptions catalog)
    {
        Enabled = configuration.GetValue<bool>("Provisioning:Enabled");
        if (!Enabled) return;
        PrivateHost = (configuration["Provisioning:PrivateHost"] ?? "").Trim().ToLowerInvariant();
        ImageId = configuration["Provisioning:ImageId"] ?? "";
        PublicPort = configuration.GetValue("Provisioning:PublicPort", 443);
        domain = billing.Domain;
        var allowedHosts = (configuration["AllowedHosts"] ?? "").Split(';', StringSplitOptions.TrimEntries);
        if (!billing.Fixture || !PrivateHost.EndsWith(".example.test", StringComparison.Ordinal)
            || !OrganizerAccessContract.ValidPrivateGatewayHost(PrivateHost, billing.Origin, false)
            || !allowedHosts.Contains(PrivateHost, StringComparer.OrdinalIgnoreCase)
            || !Regex.IsMatch(ImageId, "^sha256:[a-f0-9]{64}$", RegexOptions.CultureInvariant)
            || PublicPort is < 1 or > 65535
            || (catalog.Enabled && (catalog.Domain != domain || catalog.Port != PublicPort))
            || !configuration.GetValue<bool>("OrganizerAccess:Enabled")
            || !string.Equals(PrivateHost, configuration["OrganizerAccess:PrivateHost"], StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Provisioning requires the isolated fixture, fixed image, private gateway, compatible catalog and Organizer access.");
        executorKey = ReadKey(configuration["Provisioning:ExecutorKey"]);
        routeKey = ReadKey(configuration["Provisioning:RouteKey"]);
        if (CryptographicOperations.FixedTimeEquals(executorKey, routeKey))
            throw new InvalidOperationException("Provisioning request and route keys must differ.");
    }

    // Derives a route without trusting executor-supplied URLs or container names.
    internal string Origin(string slug) => $"https://{slug}.{domain}{(PublicPort == 443 ? "" : $":{PublicPort}")}";

    // Checks the exact operation and body and limits replay to a short database-backed window.
    internal bool Authenticate(string operation, string time, string nonceText, string signature,
        ReadOnlySpan<byte> body, DateTimeOffset now, out Guid nonce)
    {
        nonce = Guid.Empty;
        if (!Enabled || operation is not ("claim" or "report") || body.Length > 8192
            || !long.TryParse(time, NumberStyles.None, CultureInfo.InvariantCulture, out var issued)
            || issued < now.ToUnixTimeSeconds() - 30 || issued > now.ToUnixTimeSeconds() + 5
            || !Guid.TryParseExact(nonceText, "D", out nonce) || nonce == Guid.Empty || nonceText != nonce.ToString("D")
            || !Regex.IsMatch(signature, "^[a-f0-9]{64}$", RegexOptions.CultureInvariant)) return false;
        var digest = Convert.ToHexStringLower(SHA256.HashData(body));
        var canonical = Encoding.UTF8.GetBytes($"pr-provision-v1\n{operation}\n{time}\n{nonceText}\n{digest}");
        return CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(executorKey, canonical), Convert.FromHexString(signature));
    }

    // A separate proxy credential cannot claim jobs or report lifecycle changes.
    internal bool AuthenticateRoute(string value) =>
        Enabled && value.Length == 44 && TryDecodeKey(value, out var key)
        && CryptographicOperations.FixedTimeEquals(routeKey, key);

    internal static string NewLease() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    // Persist only a one-way, purpose-separated digest of the ephemeral credential.
    internal static string LeaseHash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("pr-provision-lease-v1\n" + value)));

    internal static bool ValidReport(ProvisioningReport report)
    {
        if (report.Installation == Guid.Empty || report.Lease is null
            || !Regex.IsMatch(report.Lease, "^[a-f0-9]{64}$", RegexOptions.CultureInvariant)) return false;
        if (report.Step == "fault")
            return report.Failure is "capacity" or "container" or "migration" or "health" or "backup" or "route" or "configuration" or "interrupted"
                && report.OrganizerKeyId is null && report.OrganizerPublicKey is null && report.BackupSha256 is null;
        if (report.Failure is not null) return false;
        if (report.Step == "retained")
            return report.OrganizerKeyId is null && report.OrganizerPublicKey is null
                && (report.BackupSha256 is null || ValidDigest(report.BackupSha256));
        if (report.Step == "ready")
            return report.OrganizerKeyId is Guid id && id != Guid.Empty
                && ValidPublicKey(report.OrganizerPublicKey) && ValidDigest(report.BackupSha256);
        return report.Step is "check" or "infrastructure" or "migration" or "validation"
            && report.OrganizerKeyId is null && report.OrganizerPublicKey is null && report.BackupSha256 is null;
    }

    private static bool ValidDigest(string? value) =>
        value is not null && Regex.IsMatch(value, "^[a-f0-9]{64}$", RegexOptions.CultureInvariant);

    // A runner may register only an RSA public key for its own installation.
    private static bool ValidPublicKey(string? value)
    {
        if (value is null || value.Length is < 100 or > 4096 || !value.StartsWith("-----BEGIN PUBLIC KEY-----", StringComparison.Ordinal)
            || !value.TrimEnd().EndsWith("-----END PUBLIC KEY-----", StringComparison.Ordinal)
            || value.Contains("PRIVATE KEY", StringComparison.Ordinal)) return false;
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(value);
            return rsa.KeySize is >= 2048 and <= 4096;
        }
        catch (Exception exception) when (exception is ArgumentException or CryptographicException)
        {
            return false;
        }
    }

    private static byte[] ReadKey(string? value) => TryDecodeKey(value ?? "", out var key)
        ? key : throw new InvalidOperationException("Provisioning requires independent 32-byte gateway keys.");

    private static bool TryDecodeKey(string value, out byte[] key)
    {
        key = new byte[32];
        return Convert.TryFromBase64String(value, key, out var count) && count == key.Length;
    }
}
