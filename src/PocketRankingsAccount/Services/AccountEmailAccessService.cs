using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using PocketRankingsAccount.Models;

namespace PocketRankingsAccount.Services;

public interface IAccountEmailAccessStore
{
    EmailSignupStoreResult CreateAccountWithEmail(string userName, string passwordHash, string displayName, string emailAddress, string normalizedEmail, DateTime now);
    EmailTokenTarget? CreateEmailToken(Guid personId, string purpose, string templateKey, string tokenHash, DateTime now, DateTime expiresAt);
    EmailContactStatus? GetEmailStatus(Guid personId);
    TokenConsumeResult ConsumeVerificationToken(string tokenHash, DateTime now);
    PasswordRecoveryTarget? FindPasswordRecoveryTarget(string normalizedIdentifier);
    TokenConsumeResult ExchangeRecoveryToken(string recoveryHash, string resetSessionHash, DateTime now, DateTime resetExpiresAt);
    TokenConsumeResult ResetPassword(string resetSessionHash, string passwordHash, DateTime now);
    void RecordEmailDelivery(Guid messageId, string transportKind, AccountEmailDeliveryResult result, DateTime attemptedAt, DateTime completedAt);
    bool TryConsumeAbuseAllowance(string scope, string subjectHash, string sourceHash, DateTime windowStartedAt, int subjectLimit, int sourceLimit, DateTime now);
}

public enum EmailSignupStatus { Success, InvalidEmail, InvalidPassword, UserNameTaken, EmailTaken, DeliveryPending }
public sealed record EmailSignupResult(EmailSignupStatus Status, string? Error, Person? Person);

// Owns access-email token lifecycles so controllers never handle hashes, destinations, or provider details.
public sealed class AccountEmailAccessService
{
    public const string ResetSessionCookie = "PocketRankingsAccount.PasswordReset";
    private static readonly TimeSpan VerificationLifetime = TimeSpan.FromHours(24);
    private static readonly TimeSpan RecoveryLifetime = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan ResetSessionLifetime = TimeSpan.FromMinutes(10);

    private readonly IAccountEmailAccessStore _store;
    private readonly IAccountEmailTransport _transport;
    private readonly AccountEmailDeliveryOptions _options;
    private readonly byte[]? _hashKey;

    public AccountEmailAccessService(
        IAccountEmailAccessStore store,
        IAccountEmailTransport transport,
        AccountEmailDeliveryOptions options,
        IConfiguration configuration)
    {
        _store = store;
        _transport = transport;
        _options = options;
        try
        {
            var configured = configuration["Security:FoundationHashKey"];
            var decoded = string.IsNullOrWhiteSpace(configured) ? null : Convert.FromBase64String(configured);
            _hashKey = decoded is { Length: >= 32 } ? decoded : null;
        }
        catch (FormatException)
        {
            _hashKey = null;
        }
    }

    public async Task<EmailSignupResult> SignupAsync(string userName, string password, string displayName, string emailAddress, string source, DateTime now, CancellationToken cancellationToken)
    {
        var passwordError = PasswordService.ValidateNewPassword(password);
        if (passwordError is not null)
            return new(EmailSignupStatus.InvalidPassword, passwordError, null);
        if (!TryNormalizeEmail(emailAddress, out var canonical, out var normalized))
            return new(EmailSignupStatus.InvalidEmail, "Enter a valid email address.", null);
        if (!WithinAbuseLimits("signup", normalized, source, now, TimeSpan.FromHours(1), 5, 10))
            return new(EmailSignupStatus.DeliveryPending, "Account creation is temporarily unavailable. Try again later.", null);

        var stored = _store.CreateAccountWithEmail(userName.Trim(), PasswordService.Hash(password), displayName.Trim(), canonical, normalized, now);
        if (stored.Status == EmailSignupStoreStatus.UserNameTaken)
            return new(EmailSignupStatus.UserNameTaken, "That username is already in use.", null);
        if (stored.Status == EmailSignupStoreStatus.EmailTaken)
            return new(EmailSignupStatus.EmailTaken, "That email address is already registered.", null);
        if (stored.Person is null)
            return new(EmailSignupStatus.DeliveryPending, "The account was created, but verification could not be started.", null);

        var sent = await SendVerificationAsync(stored.Person.PersonId, now, cancellationToken);
        return sent
            ? new(EmailSignupStatus.Success, null, stored.Person)
            : new(EmailSignupStatus.DeliveryPending, "Your account was created. Sign in to resend the verification email.", stored.Person);
    }

    public EmailContactStatus? GetStatus(Guid personId) => _store.GetEmailStatus(personId);

    public Task<bool> ResendVerificationAsync(Guid personId, string source, DateTime now, CancellationToken cancellationToken) =>
        WithinAbuseLimits("verification_resend", personId.ToString("N"), source, now, TimeSpan.FromHours(1), 3, 20)
            ? SendVerificationAsync(personId, now, cancellationToken)
            : Task.FromResult(false);

    public TokenConsumeStatus VerifyEmail(string rawToken, DateTime now) =>
        string.IsNullOrWhiteSpace(rawToken) || _hashKey is null
            ? TokenConsumeStatus.Invalid
            : _store.ConsumeVerificationToken(Hash("verify-email", rawToken), now).Status;

    // Always returns after bounded work without revealing whether the username or email resolves to an account.
    public async Task RequestPasswordRecoveryAsync(string identifier, string source, DateTime now, CancellationToken cancellationToken)
    {
        var normalized = NormalizeIdentifier(identifier);
        if (normalized.Length == 0 || _hashKey is null || _options.ValidationError is not null) return;
        if (!WithinAbuseLimits("password_recovery", normalized, source, now, TimeSpan.FromMinutes(15), 5, 20)) return;
        var target = _store.FindPasswordRecoveryTarget(normalized);
        if (target is null) return;
        await SendTokenEmailAsync(target.PersonId, AccountEmailPurposes.PasswordRecovery, AccountEmailTemplates.PasswordRecovery,
            RecoveryLifetime, "Reset your Pocket Rankings password", "/Account/Recover", now, cancellationToken);
    }

    public string? ExchangeRecoveryHandoff(string rawToken, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(rawToken) || _hashKey is null) return null;
        var resetSecret = CreateRandomSecret();
        var result = _store.ExchangeRecoveryToken(
            Hash("password-recovery", rawToken),
            Hash("password-reset-session", resetSecret),
            now,
            now.Add(ResetSessionLifetime));
        return result.Status == TokenConsumeStatus.Success ? resetSecret : null;
    }

    public TokenConsumeStatus ResetPassword(string resetSessionSecret, string newPassword, DateTime now, out string? error)
    {
        error = PasswordService.ValidateNewPassword(newPassword);
        if (error is not null) return TokenConsumeStatus.Invalid;
        if (string.IsNullOrWhiteSpace(resetSessionSecret) || _hashKey is null)
        {
            error = "This password reset is no longer valid.";
            return TokenConsumeStatus.Invalid;
        }
        var result = _store.ResetPassword(Hash("password-reset-session", resetSessionSecret), PasswordService.Hash(newPassword), now);
        if (result.Status != TokenConsumeStatus.Success) error = "This password reset is no longer valid.";
        return result.Status;
    }

    private Task<bool> SendVerificationAsync(Guid personId, DateTime now, CancellationToken cancellationToken) =>
        SendTokenEmailAsync(personId, AccountEmailPurposes.VerifyEmail, AccountEmailTemplates.VerifyEmail,
            VerificationLifetime, "Verify your Pocket Rankings email", "/Account/VerifyEmail", now, cancellationToken);

    private async Task<bool> SendTokenEmailAsync(Guid personId, string purpose, string templateKey, TimeSpan lifetime,
        string subject, string path, DateTime now, CancellationToken cancellationToken)
    {
        if (_hashKey is null || _options.ValidationError is not null || _transport.Kind == AccountEmailTransportKinds.Disabled)
            return false;
        var secret = CreateRandomSecret();
        var target = _store.CreateEmailToken(personId, purpose, templateKey, Hash(TokenDomain(purpose), secret), now, now.Add(lifetime));
        if (target is null) return false;
        var link = $"{_options.PublicOrigin}{path}?token={Uri.EscapeDataString(secret)}";
        var plain = purpose == AccountEmailPurposes.VerifyEmail
            ? $"Hello {target.DisplayName},\n\nVerify your Pocket Rankings email:\n{link}\n\nThis link expires in 24 hours."
            : $"Hello {target.DisplayName},\n\nReset your Pocket Rankings password:\n{link}\n\nThis link expires in 15 minutes.";
        var html = $"<p>Hello {System.Net.WebUtility.HtmlEncode(target.DisplayName)},</p><p><a href=\"{System.Net.WebUtility.HtmlEncode(link)}\">{(purpose == AccountEmailPurposes.VerifyEmail ? "Verify your email" : "Reset your password")}</a></p><p>This link expires {(purpose == AccountEmailPurposes.VerifyEmail ? "in 24 hours" : "in 15 minutes")}.</p>";
        var message = new AccountEmailMessage(target.MessageId, target.EmailAddress, subject, plain, html, templateKey);
        var started = DateTime.UtcNow;
        var result = await _transport.SendAsync(message, cancellationToken);
        _store.RecordEmailDelivery(target.MessageId, _transport.Kind, result, started, DateTime.UtcNow);
        return result.Succeeded;
    }

    public static bool TryNormalizeEmail(string candidate, out string canonical, out string normalized)
    {
        canonical = "";
        normalized = "";
        try
        {
            var address = new MailAddress(candidate.Trim());
            if (!string.Equals(address.Address, candidate.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
            canonical = address.Address;
            normalized = address.Address.ToLowerInvariant();
            return canonical.Length <= 320;
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException)
        {
            return false;
        }
    }

    public static string MaskEmail(string email)
    {
        var at = email.IndexOf('@');
        if (at <= 0) return "***";
        var local = email[..at];
        var visible = local.Length == 1 ? local : local[..1];
        return $"{visible}***{email[at..]}";
    }

    private static string NormalizeIdentifier(string value) => value.Trim().ToLowerInvariant();
    private static string TokenDomain(string purpose) => purpose == AccountEmailPurposes.VerifyEmail ? "verify-email" : "password-recovery";
    private static string CreateRandomSecret() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private string Hash(string domain, string value)
    {
        using var hmac = new HMACSHA256(_hashKey!);
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{domain}\n{value}"))).ToLowerInvariant();
    }

    // Persists only keyed, purpose-separated hashes so abuse protection survives restarts without retaining raw contacts or network addresses.
    private bool WithinAbuseLimits(string scope, string subject, string source, DateTime now, TimeSpan window, int subjectLimit, int sourceLimit)
    {
        if (_hashKey is null) return false;
        var startedAt = new DateTime((now.Ticks / window.Ticks) * window.Ticks, DateTimeKind.Utc);
        return _store.TryConsumeAbuseAllowance(
            scope,
            Hash($"abuse:{scope}:subject", subject),
            Hash($"abuse:{scope}:source", string.IsNullOrWhiteSpace(source) ? "unknown" : source),
            startedAt,
            subjectLimit,
            sourceLimit,
            now);
    }
}
