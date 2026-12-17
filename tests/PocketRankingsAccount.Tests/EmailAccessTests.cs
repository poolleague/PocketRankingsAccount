using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using PocketRankingsAccount.Models;
using PocketRankingsAccount.Services;

namespace PocketRankingsAccount.Tests;

public sealed class EmailAccessTests
{
    [Theory]
    [InlineData("Player@Example.Test", "Player@Example.Test", "player@example.test")]
    [InlineData("player+league@example.test", "player+league@example.test", "player+league@example.test")]
    public void EmailNormalizationKeepsCanonicalAddressAndBuildsStableLookup(string input, string canonical, string normalized)
    {
        Assert.True(AccountEmailAccessService.TryNormalizeEmail(input, out var actualCanonical, out var actualNormalized));
        Assert.Equal(canonical, actualCanonical);
        Assert.Equal(normalized, actualNormalized);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-an-email")]
    [InlineData("Player <player@example.test>")]
    public void EmailNormalizationRejectsNonMailboxInput(string input) =>
        Assert.False(AccountEmailAccessService.TryNormalizeEmail(input, out _, out _));

    [Fact]
    public async Task SandboxTransportAcceptsOnlyReservedFictionalDestinations()
    {
        var transport = new DeterministicFakeAccountEmailTransport();
        var accepted = await transport.SendAsync(Message("player@example.test"), CancellationToken.None);
        var refused = await transport.SendAsync(Message("player@example.com"), CancellationToken.None);

        Assert.True(accepted.Succeeded);
        Assert.False(refused.Succeeded);
        Assert.Equal("sandbox_destination_refused", refused.ResultCode);
        Assert.Single(transport.Snapshot());
    }

    [Fact]
    public async Task SignupStoresOnlyTokenHashAndSendsOneVerificationMessage()
    {
        var store = new FakeEmailAccessStore();
        var transport = new DeterministicFakeAccountEmailTransport();
        var configuration = Configuration();
        var service = new AccountEmailAccessService(store, transport, new AccountEmailDeliveryOptions(configuration, new TestEnvironment()), configuration);

        var result = await service.SignupAsync("player1", "Long-enough-passphrase-123!", "Player One", "player@example.test", "127.0.0.1", DateTime.UtcNow, CancellationToken.None);

        Assert.Equal(EmailSignupStatus.Success, result.Status);
        var message = Assert.Single(transport.Snapshot());
        Assert.NotNull(store.CreatedTokenHash);
        Assert.Equal(64, store.CreatedTokenHash!.Length);
        Assert.DoesNotContain(store.CreatedTokenHash, message.PlainTextBody, StringComparison.Ordinal);
        Assert.Equal(message.MessageId, store.DeliveredMessageId);
    }

    [Fact]
    public async Task RecoveryForUnknownIdentifierHasTheSameSuccessfulPublicCompletionAndNoDelivery()
    {
        var store = new FakeEmailAccessStore { RecoveryTarget = null };
        var transport = new DeterministicFakeAccountEmailTransport();
        var configuration = Configuration();
        var service = new AccountEmailAccessService(store, transport, new AccountEmailDeliveryOptions(configuration, new TestEnvironment()), configuration);

        await service.RequestPasswordRecoveryAsync("unknown@example.test", "127.0.0.1", DateTime.UtcNow, CancellationToken.None);

        Assert.Empty(transport.Snapshot());
        Assert.Equal(1, store.RecoveryLookups);
    }

    [Fact]
    public void SandboxConfigurationFailsClosedOutsideDevelopment()
    {
        var configuration = Configuration();
        var options = new AccountEmailDeliveryOptions(configuration, new TestEnvironment { EnvironmentName = Environments.Production });
        Assert.Contains("only in Development", options.ValidationError);
    }

    [Fact]
    public void ProductConnectUsesOnlyConfiguredFixedCallback()
    {
        var installations = new FakeInstallationConnectStore();
        var options = new AccountProductConnectOptions(Configuration(new Dictionary<string, string?>
        {
            ["Products:PlayerProfile:ConnectEnabled"] = "true",
            ["Products:PlayerProfile:CallbackUrl"] = "https://players.example.test/access/complete"
        }), new TestEnvironment { EnvironmentName = Environments.Production }, installations);

        Assert.Null(options.ValidationError);
        Assert.True(options.TryGetTarget(ProductTypes.PlayerProfile, null, out var profile));
        Assert.Equal("https://players.example.test/access/complete", profile.CallbackUrl);
        Assert.True(options.TryGetTarget(ProductTypes.Tournament, "room-one", out var tournament));
        Assert.Equal("https://room-one.tournament.example.test/player-access/complete", tournament.CallbackUrl);
        Assert.Equal(IdentityHandoffPurposes.TournamentPlayerRegistration, tournament.Purpose);
        Assert.False(options.TryGetTarget(ProductTypes.Tournament, "unknown-room", out _));
        Assert.False(options.TryGetTarget("https://attacker.example", null, out _));
    }

    [Fact]
    public void SourceContainsRequiredEmailSecurityContracts()
    {
        var root = FindRoot();
        var repository = File.ReadAllText(Path.Combine(root, "src", "PocketRankingsAccount", "Services", "AccountRepository.cs"));
        var controller = File.ReadAllText(Path.Combine(root, "src", "PocketRankingsAccount", "Controllers", "AccountController.cs"));
        var security = File.ReadAllText(Path.Combine(root, "src", "PocketRankingsAccount", "Services", "AccountSecurityFoundationService.cs"));
        var connectView = File.ReadAllText(Path.Combine(root, "src", "PocketRankingsAccount", "Views", "Account", "Connect.cshtml"));

        Assert.Contains("secu.person_email_contacts", repository);
        Assert.Contains("secu.one_time_tokens", repository);
        Assert.Contains("CHECK (length(token_hash) = 64)", repository);
        Assert.Contains("secu.abuse_windows", repository);
        Assert.Contains("ux_person_credentials_user_name_ci", repository);
        Assert.Contains("security_generation=security_generation+1", repository);
        Assert.Contains("[ResponseCache(NoStore = true", controller);
        Assert.Contains("SameSite = SameSiteMode.Strict", controller);
        Assert.Contains("EnsureBetaEntitlement", controller);
        Assert.Contains("name = person.DisplayName", security);
        Assert.Contains("purpose", security);
        Assert.Contains("installation", security);
        Assert.Contains("method=\"post\"", connectView);
        Assert.DoesNotContain("?token=", connectView, StringComparison.OrdinalIgnoreCase);
    }

    private static AccountEmailMessage Message(string destination) =>
        new(Guid.NewGuid(), destination, "Subject", "Text", "<p>Text</p>", AccountEmailTemplates.VerifyEmail);

    private static IConfiguration Configuration() => Configuration(new Dictionary<string, string?>
    {
        ["Communications:Email:Mode"] = AccountEmailTransportKinds.Sandbox,
        ["Account:PublicOrigin"] = "http://localhost:8081",
        ["Security:FoundationHashKey"] = Convert.ToBase64String(Enumerable.Range(1, 32).Select(value => (byte)value).ToArray())
    });

    private static IConfiguration Configuration(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "PocketRankingsAccount.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new DirectoryNotFoundException();
    }

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "PocketRankingsAccount.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class FakeEmailAccessStore : IAccountEmailAccessStore
    {
        private readonly Person person = new() { Id = 1, PersonId = Guid.NewGuid(), DisplayName = "Player One", IsActive = true, CreatedAt = DateTime.UtcNow };
        public string? CreatedTokenHash { get; private set; }
        public Guid? DeliveredMessageId { get; private set; }
        public int RecoveryLookups { get; private set; }
        public PasswordRecoveryTarget? RecoveryTarget { get; set; }

        public EmailSignupStoreResult CreateAccountWithEmail(string userName, string passwordHash, string displayName, string emailAddress, string normalizedEmail, DateTime now) =>
            new(EmailSignupStoreStatus.Success, person, new PersonEmailContact(1, 1, emailAddress, normalizedEmail, true, null, now, now));

        public EmailTokenTarget? CreateEmailToken(Guid personId, string purpose, string templateKey, string tokenHash, DateTime now, DateTime expiresAt)
        {
            CreatedTokenHash = tokenHash;
            return new(Guid.NewGuid(), Guid.NewGuid(), 1, person.PersonId, 1, "player@example.test", person.DisplayName, purpose, templateKey, expiresAt);
        }

        public EmailContactStatus? GetEmailStatus(Guid personId) => new("p***@example.test", false, null);
        public TokenConsumeResult ConsumeVerificationToken(string tokenHash, DateTime now) => new(TokenConsumeStatus.Success, person.PersonId, person.Id);

        public PasswordRecoveryTarget? FindPasswordRecoveryTarget(string normalizedIdentifier)
        {
            RecoveryLookups++;
            return RecoveryTarget;
        }

        public TokenConsumeResult ExchangeRecoveryToken(string recoveryHash, string resetSessionHash, DateTime now, DateTime resetExpiresAt) => new(TokenConsumeStatus.Success, person.PersonId, person.Id);
        public TokenConsumeResult ResetPassword(string resetSessionHash, string passwordHash, DateTime now) => new(TokenConsumeStatus.Success, person.PersonId, person.Id);

        public void RecordEmailDelivery(Guid messageId, string transportKind, AccountEmailDeliveryResult result, DateTime attemptedAt, DateTime completedAt) =>
            DeliveredMessageId = messageId;

        public bool TryConsumeAbuseAllowance(string scope, string subjectHash, string sourceHash, DateTime windowStartedAt, int subjectLimit, int sourceLimit, DateTime now) => true;
    }

    private sealed class FakeInstallationConnectStore : IProductInstallationConnectStore
    {
        // Returns one known installation so tests prove browser-supplied destinations are never accepted.
        public ProductInstallationConnectTarget? FindReadyConnectTarget(string productType, string installationKey) =>
            productType == ProductTypes.Tournament && installationKey == "room-one"
                ? new ProductInstallationConnectTarget(productType, installationKey, "https://room-one.tournament.example.test/player-access/complete")
                : null;
    }
}
