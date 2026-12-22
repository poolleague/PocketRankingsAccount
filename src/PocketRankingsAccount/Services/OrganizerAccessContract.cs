using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using PocketRankingsAccount.Models;

namespace PocketRankingsAccount.Services;

// Validates only fixed owner-managed routes, and authenticates the exact private decision request.
public static class OrganizerAccessContract
{
    public static bool ValidInstallation(string? value) => value is not null &&
        Regex.IsMatch(value, "^[a-z0-9](?:[a-z0-9-]{1,38}[a-z0-9])$", RegexOptions.CultureInvariant);

    public static bool ValidChallenge(string? value) => value is not null &&
        Regex.IsMatch(value, "^[A-Za-z0-9_-]{43}$", RegexOptions.CultureInvariant);

    public static bool ValidCallback(OrganizerConnectTarget target, bool development) =>
        Uri.TryCreate(target.PublicOrigin, UriKind.Absolute, out var origin) &&
        Uri.TryCreate(target.CallbackUrl, UriKind.Absolute, out var callback) &&
        (origin.Scheme == Uri.UriSchemeHttps || (development && origin.Scheme == Uri.UriSchemeHttp)) &&
        origin.AbsolutePath == "/" && origin.Query == "" && origin.Fragment == "" && origin.UserInfo == "" &&
        callback.GetLeftPart(UriPartial.Authority) == origin.GetLeftPart(UriPartial.Authority) &&
        callback.AbsolutePath == "/organizer-access/complete" &&
        callback.UserInfo == "" && callback.Query == "" && callback.Fragment == "";

    // The private decision listener has a separate exact hostname from the browser-facing Account origin.
    public static bool ValidPrivateGatewayHost(string? host, string? publicOrigin, bool development) =>
        !string.IsNullOrWhiteSpace(host) && Uri.CheckHostName(host) != UriHostNameType.Unknown &&
        Uri.TryCreate(publicOrigin, UriKind.Absolute, out var origin) &&
        (origin.Scheme == Uri.UriSchemeHttps || (development && origin.Scheme == Uri.UriSchemeHttp)) &&
        origin.AbsolutePath == "/" && origin.UserInfo == "" && origin.Query == "" && origin.Fragment == "" &&
        !string.Equals(host, origin.Host, StringComparison.OrdinalIgnoreCase);

    // A short request window bounds replay. Every verified request still performs a fresh database decision.
    public static bool Verify(OrganizerAccessRequest request, string? signature, string publicKeyPem, DateTimeOffset now)
    {
        if (publicKeyPem.Contains("PRIVATE KEY", StringComparison.Ordinal) || !ValidInstallation(request.Installation) || request.KeyId == Guid.Empty ||
            request.PersonId == Guid.Empty || request.HandoffId == Guid.Empty || request.Nonce == Guid.Empty ||
            request.Generation < 1 || request.IssuedAt < now.ToUnixTimeSeconds() - 30 ||
            request.IssuedAt > now.ToUnixTimeSeconds() + 5 || signature is null || signature.Length > 2048)
            return false;
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(publicKeyPem);
            return rsa.KeySize >= 2048 && rsa.VerifyData(Canonical(request), Convert.FromBase64String(signature),
                HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException or ArgumentException)
        {
            return false;
        }
    }

    public static byte[] Canonical(OrganizerAccessRequest request) => Encoding.UTF8.GetBytes(FormattableString.Invariant(
        $"pocketrankings-organizer-access-v1\n{request.Installation}\n{request.KeyId:D}\n{request.PersonId:D}\n{request.Generation}\n{request.HandoffId:D}\n{request.IssuedAt}\n{request.Nonce:D}"));
}
