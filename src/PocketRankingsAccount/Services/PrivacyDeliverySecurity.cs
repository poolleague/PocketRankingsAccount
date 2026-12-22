using System.Security.Cryptography;
using System.Text;
using PocketRankingsAccount.Models;

namespace PocketRankingsAccount.Services;

// Only explicit private HTTPS routes are eligible for the signed delivery worker.
public sealed class PrivacyDeliveryOptions
{
    private readonly HashSet<string> allowedHosts;
    public bool Enabled { get; }
    public string ProfileInstallationKey { get; }
    public string StatusHost { get; }
    public bool Development { get; }

    public PrivacyDeliveryOptions(IConfiguration configuration, IHostEnvironment environment)
    {
        Enabled = configuration.GetValue<bool>("PrivacyDelivery:Enabled");
        ProfileInstallationKey = configuration["PrivacyDelivery:ProfileInstallationKey"] ?? "";
        StatusHost = configuration["PrivacyDelivery:StatusHost"] ?? "";
        Development = environment.IsDevelopment();
        allowedHosts = (configuration["PrivacyDelivery:AllowedPrivateHosts"] ?? "").Split(';',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!Enabled) return;
        if (!ValidInstallation(ProfileInstallationKey) || allowedHosts.Count == 0 ||
            allowedHosts.Any(host => Uri.CheckHostName(host)==UriHostNameType.Unknown) ||
            !OrganizerAccessContract.ValidPrivateGatewayHost(StatusHost, configuration["Account:PublicOrigin"], Development) ||
            (!Development && !(configuration["AllowedHosts"] ?? "").Split(';',StringSplitOptions.TrimEntries).Contains(StatusHost,StringComparer.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Privacy delivery requires a stable Profile installation, exact private delivery hosts and separate private status host.");
        if (Uri.TryCreate(configuration["Account:PublicOrigin"],UriKind.Absolute,out var origin) && allowedHosts.Contains(origin.Host))
            throw new InvalidOperationException("Privacy delivery destinations cannot include Account's public hostname.");
        ProductionHostingSecurity.RequireRsaKey(configuration,"Security:TokenSigningPrivateKeyPem", privateKey:true);
    }

    public static bool ValidInstallation(string? value) => value is not null &&
        System.Text.RegularExpressions.Regex.IsMatch(value,"^[a-z0-9][a-z0-9-]{1,98}[a-z0-9]$");

    public bool ValidDestination(string endpoint) =>
        Uri.TryCreate(endpoint,UriKind.Absolute,out var uri) &&
        (uri.Scheme==Uri.UriSchemeHttps || (Development && uri.Scheme==Uri.UriSchemeHttp)) &&
        allowedHosts.Contains(uri.Host) && uri.AbsolutePath=="/internal/privacy/player-data-erasure" &&
        uri.UserInfo=="" && uri.Query=="" && uri.Fragment=="";
}

// Validates a non-identifying response against the exact persisted attempt, route scope, current time and registered receipt key.
public static class PrivacyReceiptVerifier
{
    public static bool Verify(PrivacyDeliveryClaim claim, PrivacyDeliveryReceipt? receipt, DateTimeOffset now)
    {
        if (receipt is null || !receipt.Completed || receipt.Product!=claim.Product || receipt.Installation!=claim.Installation ||
            receipt.RequestId!=claim.RequestId || receipt.AttemptId!=claim.AttemptId || receipt.KeyId!=claim.ReceiptKeyId ||
            receipt.IssuedAt<now.ToUnixTimeSeconds()-120 || receipt.IssuedAt>now.ToUnixTimeSeconds()+5 ||
            string.IsNullOrWhiteSpace(receipt.Signature) || receipt.Signature.Length>2048 ||
            claim.ReceiptPublicKeyPem.Contains("PRIVATE KEY",StringComparison.Ordinal)) return false;
        try
        {
            using var key=RSA.Create();
            key.ImportFromPem(claim.ReceiptPublicKeyPem);
            return key.KeySize>=2048 && key.VerifyData(Canonical(receipt),Convert.FromBase64String(receipt.Signature),
                HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        }
        catch(Exception exception) when(exception is ArgumentException or FormatException or CryptographicException) { return false; }
    }

    public static byte[] Canonical(PrivacyDeliveryReceipt receipt) => Encoding.UTF8.GetBytes(FormattableString.Invariant(
        $"pocketrankings-privacy-receipt-v1\n{receipt.Product}\n{receipt.Installation}\n{receipt.RequestId:D}\n{receipt.AttemptId:D}\n{receipt.KeyId:D}\n{(receipt.Completed ? 1 : 0)}\n{(receipt.Duplicate ? 1 : 0)}\n{receipt.IssuedAt}"));
}
