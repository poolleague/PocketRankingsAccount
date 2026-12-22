namespace PocketRankingsAccount.Models;

// Names signed handoff purposes so free player access can never be confused with an organizer entitlement.
public static class IdentityHandoffPurposes
{
    public const string ProductAccess = "product_access";
    public const string TournamentPlayerRegistration = "tournament_player_registration";
    public const string TournamentOrganizerAccess = "tournament_organizer_access";
}

// Provides only the owner-approved destination needed to finish one installation-bound handoff.
public sealed record ProductInstallationConnectTarget(string ProductType, string InstallationKey, string CallbackUrl);

// Keeps callback resolution behind a narrow boundary so browser input can never become a redirect target.
public interface IProductInstallationConnectStore
{
    ProductInstallationConnectTarget? FindReadyConnectTarget(string productType, string installationKey);
}

// Carries the exact fixed destination and signed-token scope selected by Account, never by the browser.
public sealed record ProductConnectTarget(string ProductName, string CallbackUrl, string Purpose, string? InstallationKey);

// Renders one fixed-destination form post so the signed proof never appears in a browser URL.
public sealed record ProductConnectViewModel(string ProductName, string CallbackUrl, string Token, string State);
