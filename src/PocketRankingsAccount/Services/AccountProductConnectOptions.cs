using System.Text.RegularExpressions;
using PocketRankingsAccount.Models;

namespace PocketRankingsAccount.Services;

// Keeps every product callback in owner-controlled configuration instead of accepting an open redirect from the browser.
public sealed class AccountProductConnectOptions
{
    private readonly bool playerProfileEnabled;
    private readonly string playerProfileCallback;
    private readonly IProductInstallationConnectStore installationStore;
    private readonly bool development;

    public AccountProductConnectOptions(IConfiguration configuration, IHostEnvironment environment, IProductInstallationConnectStore installationStore)
    {
        playerProfileEnabled = configuration.GetValue<bool>("Products:PlayerProfile:ConnectEnabled");
        playerProfileCallback = configuration["Products:PlayerProfile:CallbackUrl"]?.Trim() ?? "";
        this.installationStore = installationStore;
        development = environment.IsDevelopment();
    }

    public string? ValidationError => Validate("Player Profile", playerProfileEnabled, playerProfileCallback);

    // Resolves Tournament destinations from the ready installation registry and retains the fixed Profile destination.
    public bool TryGetTarget(string productType, string? installationKey, out ProductConnectTarget target)
    {
        target = new ProductConnectTarget("", "", "", null);
        if (ValidationError is not null) return false;
        if (productType == ProductTypes.PlayerProfile && playerProfileEnabled)
        {
            target = new ProductConnectTarget("Player Profile", playerProfileCallback, IdentityHandoffPurposes.ProductAccess, null);
            return true;
        }

        if (productType != ProductTypes.Tournament || string.IsNullOrWhiteSpace(installationKey)
            || !Regex.IsMatch(installationKey, "^[a-z0-9](?:[a-z0-9-]{1,38}[a-z0-9])$", RegexOptions.CultureInvariant))
        {
            return false;
        }

        var installation = installationStore.FindReadyConnectTarget(productType, installationKey);
        if (installation is null || Validate("Tournament", true, installation.CallbackUrl) is not null) return false;
        target = new ProductConnectTarget("Tournament", installation.CallbackUrl, IdentityHandoffPurposes.TournamentPlayerRegistration, installation.InstallationKey);
        return true;
    }

    private string? Validate(string productName, bool enabled, string value) =>
        !enabled ? null :
        !Uri.TryCreate(value, UriKind.Absolute, out var callback) ? $"The {productName} callback must be an absolute URL." :
        !development && callback.Scheme != Uri.UriSchemeHttps ? $"The {productName} callback must use HTTPS outside Development." : null;
}
