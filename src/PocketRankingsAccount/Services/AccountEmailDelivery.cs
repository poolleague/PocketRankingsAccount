using System.Collections.Concurrent;
using System.Net;
using System.Net.Mail;
using PocketRankingsAccount.Models;

namespace PocketRankingsAccount.Services;

public static class AccountEmailTransportKinds
{
    public const string Disabled = "disabled";
    public const string Sandbox = "sandbox";
    public const string Smtp = "smtp";
}

// Centralizes fail-closed delivery configuration so controllers and templates never read provider secrets.
public sealed class AccountEmailDeliveryOptions
{
    public AccountEmailDeliveryOptions(IConfiguration configuration, IHostEnvironment environment)
    {
        Mode = (configuration["Communications:Email:Mode"] ?? AccountEmailTransportKinds.Disabled).Trim().ToLowerInvariant();
        PublicOrigin = (configuration["Account:PublicOrigin"] ?? "").Trim().TrimEnd('/');
        SmtpHost = (configuration["Communications:Email:Smtp:Host"] ?? "").Trim();
        SmtpPort = Math.Clamp(configuration.GetValue("Communications:Email:Smtp:Port", 587), 1, 65535);
        SmtpUseTls = configuration.GetValue("Communications:Email:Smtp:UseTls", true);
        SmtpUsername = (configuration["Communications:Email:Smtp:Username"] ?? "").Trim();
        SmtpPassword = configuration["Communications:Email:Smtp:Password"] ?? "";
        FromAddress = (configuration["Communications:Email:Smtp:FromAddress"] ?? "").Trim();
        FromName = (configuration["Communications:Email:Smtp:FromName"] ?? "Pocket Rankings").Trim();
        IsDevelopment = environment.IsDevelopment();
    }

    public string Mode { get; }
    public string PublicOrigin { get; }
    public string SmtpHost { get; }
    public int SmtpPort { get; }
    public bool SmtpUseTls { get; }
    public string SmtpUsername { get; }
    public string SmtpPassword { get; }
    public string FromAddress { get; }
    public string FromName { get; }
    public bool IsDevelopment { get; }

    public string? ValidationError
    {
        get
        {
            if (Mode is not (AccountEmailTransportKinds.Disabled or AccountEmailTransportKinds.Sandbox or AccountEmailTransportKinds.Smtp))
                return "The configured Account email transport is unsupported.";
            if (Mode == AccountEmailTransportKinds.Sandbox && !IsDevelopment)
                return "The Account sandbox email transport is allowed only in Development.";
            if (Mode != AccountEmailTransportKinds.Disabled && !Uri.TryCreate(PublicOrigin, UriKind.Absolute, out var origin))
                return "Account:PublicOrigin must be an absolute address when email delivery is enabled.";
            if (Mode != AccountEmailTransportKinds.Disabled && Uri.TryCreate(PublicOrigin, UriKind.Absolute, out origin) &&
                !IsDevelopment && !string.Equals(origin.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return "Account:PublicOrigin must use HTTPS outside Development.";
            if (Mode == AccountEmailTransportKinds.Smtp &&
                (string.IsNullOrWhiteSpace(SmtpHost) || string.IsNullOrWhiteSpace(FromAddress)))
                return "SMTP host and sender address are required when Account SMTP delivery is enabled.";
            if (Mode == AccountEmailTransportKinds.Smtp &&
                string.IsNullOrWhiteSpace(SmtpUsername) != string.IsNullOrWhiteSpace(SmtpPassword))
                return "SMTP username and password must be configured together.";
            return null;
        }
    }
}

public interface IAccountEmailTransport
{
    string Kind { get; }
    Task<AccountEmailDeliveryResult> SendAsync(AccountEmailMessage message, CancellationToken cancellationToken);
}

// Makes an unconfigured Production deployment inert instead of silently discarding an access email as sent.
public sealed class DisabledAccountEmailTransport : IAccountEmailTransport
{
    public string Kind => AccountEmailTransportKinds.Disabled;
    public Task<AccountEmailDeliveryResult> SendAsync(AccountEmailMessage message, CancellationToken cancellationToken) =>
        Task.FromResult(AccountEmailDeliveryResult.Rejected("transport_disabled"));
}

// Captures fictional Development messages in memory and refuses every real-world destination.
public sealed class DeterministicFakeAccountEmailTransport : IAccountEmailTransport
{
    private readonly ConcurrentQueue<AccountEmailMessage> _messages = new();
    public string Kind => AccountEmailTransportKinds.Sandbox;
    public IReadOnlyList<AccountEmailMessage> Snapshot() => _messages.ToArray();

    public Task<AccountEmailDeliveryResult> SendAsync(AccountEmailMessage message, CancellationToken cancellationToken)
    {
        if (!message.Destination.EndsWith("@example.test", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(AccountEmailDeliveryResult.Rejected("sandbox_destination_refused"));
        _messages.Enqueue(message);
        return Task.FromResult(AccountEmailDeliveryResult.Success());
    }
}

// Keeps the provider boundary at SMTP so changing vendors does not affect signup, verification, or recovery logic.
public sealed class SmtpAccountEmailTransport(AccountEmailDeliveryOptions options) : IAccountEmailTransport
{
    public string Kind => AccountEmailTransportKinds.Smtp;

    public async Task<AccountEmailDeliveryResult> SendAsync(AccountEmailMessage message, CancellationToken cancellationToken)
    {
        if (options.ValidationError is not null)
            return AccountEmailDeliveryResult.Rejected("configuration_invalid");

        try
        {
            using var mail = new MailMessage
            {
                From = new MailAddress(options.FromAddress, options.FromName),
                Subject = message.Subject,
                Body = message.HtmlBody,
                IsBodyHtml = true
            };
            mail.To.Add(new MailAddress(message.Destination));
            mail.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(message.PlainTextBody, null, "text/plain"));

            using var client = new SmtpClient(options.SmtpHost, options.SmtpPort)
            {
                EnableSsl = options.SmtpUseTls,
                UseDefaultCredentials = false,
                Credentials = string.IsNullOrWhiteSpace(options.SmtpUsername)
                    ? null
                    : new NetworkCredential(options.SmtpUsername, options.SmtpPassword),
                DeliveryMethod = SmtpDeliveryMethod.Network,
                Timeout = 10_000
            };
            await client.SendMailAsync(mail, cancellationToken).WaitAsync(TimeSpan.FromSeconds(12), cancellationToken);
            return AccountEmailDeliveryResult.Success();
        }
        catch (SmtpException exception)
        {
            var retryable = exception.StatusCode is SmtpStatusCode.GeneralFailure or SmtpStatusCode.MailboxBusy or
                SmtpStatusCode.TransactionFailed or SmtpStatusCode.ServiceNotAvailable;
            return AccountEmailDeliveryResult.Rejected("smtp_rejected", retryable);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return AccountEmailDeliveryResult.Rejected("smtp_timeout", true);
        }
        catch (Exception)
        {
            return AccountEmailDeliveryResult.Rejected("smtp_failure", true);
        }
    }
}
