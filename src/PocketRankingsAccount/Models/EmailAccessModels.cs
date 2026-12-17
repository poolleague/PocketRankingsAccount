namespace PocketRankingsAccount.Models;

// Keeps verified contact state inside Account, the only product allowed to own a person's email address.
public sealed record PersonEmailContact(
    int Id,
    int PersonRecordId,
    string EmailAddress,
    string NormalizedEmail,
    bool IsPrimary,
    DateTime? VerifiedAt,
    DateTime CreatedAt,
    DateTime UpdatedAt)
{
    public bool IsVerified => VerifiedAt.HasValue;
}

// Exposes only a masked destination to authenticated pages and audit-safe status messages.
public sealed record EmailContactStatus(string MaskedEmail, bool IsVerified, DateTime? VerifiedAt);

public static class AccountEmailPurposes
{
    public const string VerifyEmail = "verify_email";
    public const string PasswordRecovery = "password_recovery";
    public const string PasswordResetSession = "password_reset_session";
}

public static class AccountEmailTemplates
{
    public const string VerifyEmail = "account_verify_email";
    public const string PasswordRecovery = "account_password_recovery";
}

public sealed record AccountEmailMessage(
    Guid MessageId,
    string Destination,
    string Subject,
    string PlainTextBody,
    string HtmlBody,
    string TemplateKey);

public sealed record AccountEmailDeliveryResult(bool Succeeded, bool Retryable, string ResultCode)
{
    public static AccountEmailDeliveryResult Success() => new(true, false, "accepted");
    public static AccountEmailDeliveryResult Rejected(string code, bool retryable = false) => new(false, retryable, code);
}

public enum EmailSignupStoreStatus { Success, UserNameTaken, EmailTaken }
public sealed record EmailSignupStoreResult(EmailSignupStoreStatus Status, Person? Person, PersonEmailContact? Contact);

public sealed record EmailTokenTarget(
    Guid TokenId,
    Guid MessageId,
    int PersonRecordId,
    Guid PersonId,
    int ContactId,
    string EmailAddress,
    string DisplayName,
    string Purpose,
    string TemplateKey,
    DateTime ExpiresAt);

public sealed record PasswordRecoveryTarget(
    int PersonRecordId,
    Guid PersonId,
    int CredentialId,
    int ContactId,
    string EmailAddress,
    string DisplayName);

public enum TokenConsumeStatus { Success, Invalid, Expired, AlreadyUsed }
public sealed record TokenConsumeResult(TokenConsumeStatus Status, Guid? PersonId = null, int? PersonRecordId = null);
