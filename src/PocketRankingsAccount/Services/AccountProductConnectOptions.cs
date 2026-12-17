namespace PocketRankingsAccount.Services;

// Keeps every product callback in owner-controlled configuration instead of accepting an open redirect from the browser.
public sealed class AccountProductConnectOptions
{
    private readonly bool playerProfileEnabled;
    private readonly string playerProfileCallback;
    private readonly bool development;

    public AccountProductConnectOptions(IConfiguration configuration, IHostEnvironment environment)
    {
        playerProfileEnabled = configuration.GetValue<bool>("Products:PlayerProfile:ConnectEnabled");
        playerProfileCallback = configuration["Products:PlayerProfile:CallbackUrl"]?.Trim() ?? "";
        development = environment.IsDevelopment();
    }

    public string? ValidationError =>
        !playerProfileEnabled ? null :
        !Uri.TryCreate(playerProfileCallback, UriKind.Absolute, out var callback) ? "The Player Profile callback must be an absolute URL." :
        !development && callback.Scheme != Uri.UriSchemeHttps ? "The Player Profile callback must use HTTPS outside Development." :
        null;

    public bool TryGetCallback(string productType, out string callback)
    {
        callback = "";
        if (!playerProfileEnabled || ValidationError is not null || productType != PocketRankingsAccount.Models.ProductTypes.PlayerProfile) return false;
        callback = playerProfileCallback;
        return true;
    }
}
