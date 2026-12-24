using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.HttpOverrides;

namespace PocketRankingsAccount.Services;

// Production hosting configuration is deliberately local to the product until a shared library phase is approved.
public sealed class ProductionHostingSecurity : IDisposable
{
    private readonly X509Certificate2 current;
    private readonly X509Certificate2? previous;

    private ProductionHostingSecurity(X509Certificate2 current, X509Certificate2? previous)
    {
        this.current = current;
        this.previous = previous;
    }

    // A protected, separately mounted file takes precedence over process environment configuration.
    public static void AddSecretFiles(ConfigurationManager configuration) =>
        configuration.AddKeyPerFile("/run/secrets/pocketrankings/config", optional: true);

    // Reject missing/wildcard ingress or ephemeral protection settings before starting the product.
    public static ProductionHostingSecurity? Configure(WebApplicationBuilder builder, string product)
    {
        if (builder.Environment.IsDevelopment()) return null;

        var config = builder.Configuration;
        var instance = config["Deployment:InstanceId"] ?? "";
        if (!Regex.IsMatch(instance, "^[a-z0-9][a-z0-9-]{1,98}[a-z0-9]$"))
            throw new InvalidOperationException("Deployment:InstanceId must be a stable 3–100 character installation slug.");

        var proxy = ParseTrustedProxy(config["Deployment:TrustedProxyAddress"]);
        ValidateAllowedHosts(config["AllowedHosts"]);
        builder.Services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
            options.KnownProxies.Add(proxy);
            options.ForwardLimit = 1;
        });
        builder.Services.AddHttpsRedirection(options => options.HttpsPort = 443);

        var ringPath = config["Deployment:DataProtectionKeyRingPath"];
        if (string.IsNullOrWhiteSpace(ringPath) || !Path.IsPathFullyQualified(ringPath) || !Directory.Exists(ringPath))
            throw new InvalidOperationException("Deployment:DataProtectionKeyRingPath must be an existing absolute mounted directory.");
        ValidateRing(ringPath);

        var current = ReadCertificate(config["Deployment:DataProtectionCertificatePath"], config["Deployment:DataProtectionCertificatePassword"], requireCurrent: true);
        X509Certificate2? previous = null;
        try
        {
            var previousPath = config["Deployment:DataProtectionPreviousCertificatePath"];
            if (!string.IsNullOrWhiteSpace(previousPath))
                previous = ReadCertificate(previousPath, config["Deployment:DataProtectionPreviousCertificatePassword"], requireCurrent: false);

            // Even if a volume is mounted incorrectly, an installation cannot decrypt another installation's cookies.
            var protection = builder.Services.AddDataProtection()
                .SetApplicationName($"{product}:{instance}")
                .PersistKeysToFileSystem(new DirectoryInfo(ringPath))
                .ProtectKeysWithCertificate(current);
            if (previous is not null) protection.UnprotectKeysWithAnyCertificate(current, previous);
            return new ProductionHostingSecurity(current, previous);
        }
        catch
        {
            current.Dispose();
            previous?.Dispose();
            throw;
        }
    }

    // Detects an unreadable existing ring or missing rotation certificate before serving user sessions.
    public static void VerifyKeyRing(IServiceProvider services)
    {
        try
        {
            var manager = services.GetRequiredService<IKeyManager>();
            foreach (var key in manager.GetAllKeys().Where(key => !key.IsRevoked))
            {
                if (key.CreateEncryptor() is null)
                    throw new CryptographicException();
            }

            var protector = services.GetRequiredService<IDataProtectionProvider>().CreateProtector("deployment-readiness");
            var sample = Guid.NewGuid().ToString("N");
            if (protector.Unprotect(protector.Protect(sample)) != sample)
                throw new CryptographicException();
        }
        catch (Exception exception) when (exception is CryptographicException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new InvalidOperationException("The encrypted session key ring cannot be used. Verify the mounted directory and rotation certificates.");
        }
    }

    // A single exact proxy address keeps forwarded scheme and client IP assertions from untrusted callers.
    public static IPAddress ParseTrustedProxy(string? value)
    {
        if (!IPAddress.TryParse(value, out var proxy) || proxy.Equals(IPAddress.Any) || proxy.Equals(IPAddress.IPv6Any) ||
            proxy.Equals(IPAddress.Broadcast) || proxy.IsIPv6Multicast)
            throw new InvalidOperationException("Deployment:TrustedProxyAddress must be one explicit proxy IP address.");
        return proxy;
    }

    // Require a finite hostname allowlist. ASP.NET Core's built-in Host Filtering middleware enforces it.
    public static void ValidateAllowedHosts(string? value)
    {
        var hosts = (value ?? "").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (hosts.Length == 0 || hosts.Any(host => Uri.CheckHostName(host) != UriHostNameType.Dns || host.Contains('*')))
            throw new InvalidOperationException("AllowedHosts must list exact deployment hostnames separated by semicolons.");
    }

    // Only cryptographically sized, explicitly configured keys may protect live identity/abuse state.
    public static void RequireHashKey(IConfiguration configuration, string setting)
    {
        if (!TryReadKey(configuration[setting], out var bytes))
            throw new InvalidOperationException($"{setting} must decode from base64 to at least 32 bytes.");
        CryptographicOperations.ZeroMemory(bytes);
    }

    // Distinct purposes have separate keys, including when their base64 representations differ only in whitespace.
    public static void RequireDistinctHashKeys(IConfiguration configuration, string first, string second)
    {
        RequireHashKey(configuration, first);
        RequireHashKey(configuration, second);
        TryReadKey(configuration[first], out var a);
        TryReadKey(configuration[second], out var b);
        try
        {
            if (CryptographicOperations.FixedTimeEquals(a, b))
                throw new InvalidOperationException($"{first} and {second} must use separate keys.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(a);
            CryptographicOperations.ZeroMemory(b);
        }
    }

    private static bool TryReadKey(string? value, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(value)) return false;
        try
        {
            bytes = Convert.FromBase64String(value);
            if (bytes.Length >= 32 && bytes.Distinct().Take(2).Count() == 2) return true;
            CryptographicOperations.ZeroMemory(bytes);
            bytes = [];
            return false;
        }
        catch (FormatException) { return false; }
    }

    // Producers require a usable private key; consumers reject accidentally distributed private key material.
    public static void RequireRsaKey(IConfiguration configuration, string setting, bool privateKey)
    {
        var pem = configuration[setting];
        try
        {
            if (string.IsNullOrWhiteSpace(pem) || (!privateKey && pem.Contains("PRIVATE KEY", StringComparison.Ordinal)))
                throw new CryptographicException();
            using var rsa = RSA.Create();
            rsa.ImportFromPem(pem);
            if (rsa.KeySize < 2048) throw new CryptographicException();
            if (privateKey) _ = rsa.SignData(Array.Empty<byte>(), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (Exception exception) when (exception is ArgumentException or CryptographicException)
        {
            throw new InvalidOperationException($"{setting} must contain a valid RSA {(privateKey ? "private" : "public")} key of at least 2048 bits.");
        }
    }

    // Refuse a plaintext legacy key ring instead of silently preserving unencrypted session keys.
    private static void ValidateRing(string path)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "key-*.xml"))
            {
                var document = XDocument.Load(file);
                if (!document.Descendants().Any(element => element.Name.LocalName == "encryptedSecret"))
                    throw new CryptographicException();
            }

            // Test write access without leaving a probe or generating an unprotected key.
            using var probe = new FileStream(Path.Combine(path, $".write-probe-{Guid.NewGuid():N}"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Xml.XmlException or CryptographicException)
        {
            throw new InvalidOperationException("The session key ring must be writable and contain only encrypted key files.");
        }
    }

    // Never include the certificate path, password, or crypto exception in startup failures.
    private static X509Certificate2 ReadCertificate(string? path, string? password, bool requireCurrent)
    {
        X509Certificate2? certificate = null;
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || string.IsNullOrWhiteSpace(password))
                throw new CryptographicException();

            certificate = X509CertificateLoader.LoadPkcs12FromFile(path, password, X509KeyStorageFlags.EphemeralKeySet);
            using var privateKey = certificate.GetRSAPrivateKey();
            if (privateKey is null || privateKey.KeySize < 2048 ||
                (requireCurrent && (certificate.NotBefore.ToUniversalTime() > DateTime.UtcNow || certificate.NotAfter.ToUniversalTime() <= DateTime.UtcNow)))
                throw new CryptographicException();
            return certificate;
        }
        catch (Exception exception) when (exception is CryptographicException or IOException or ArgumentException)
        {
            certificate?.Dispose();
            throw new InvalidOperationException("A readable, password-protected RSA session-protection certificate is required.");
        }
    }

    public void Dispose()
    {
        current.Dispose();
        previous?.Dispose();
    }
}
