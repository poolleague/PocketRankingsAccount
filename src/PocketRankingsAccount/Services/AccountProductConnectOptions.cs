namespace PocketRankingsAccount.Services;

// Keeps every product callback in owner-controlled configuration instead of accepting an open redirect from the browser.
public sealed class AccountProductConnectOptions
{
    private readonly bool playerProfileEnabled;
    private readonly string playerProfileCallback;
    private readonly bool tournamentEnabled;
    private readonly string tournamentCallback;
    private readonly bool development;

    public AccountProductConnectOptions(IConfiguration configuration, IHostEnvironment environment)
    {
        playerProfileEnabled = configuration.GetValue<bool>("Products:PlayerProfile:ConnectEnabled");
        playerProfileCallback = configuration["Products:PlayerProfile:CallbackUrl"]?.Trim() ?? "";
        tournamentEnabled = configuration.GetValue<bool>("Products:Tournament:ConnectEnabled");
        tournamentCallback = configuration["Products:Tournament:CallbackUrl"]?.Trim() ?? "";
        development = environment.IsDevelopment();
    }

    public string? ValidationError => Validate("Player Profile", playerProfileEnabled, playerProfileCallback) ??
                                      Validate("Tournament", tournamentEnabled, tournamentCallback);

    public bool TryGetCallback(string productType, out string callback)
    {
        callback = "";
        if (ValidationError is not null) return false;
        if (productType == PocketRankingsAccount.Models.ProductTypes.PlayerProfile && playerProfileEnabled) callback = playerProfileCallback;
        else if (productType == PocketRankingsAccount.Models.ProductTypes.Tournament && tournamentEnabled) callback = tournamentCallback;
        return callback.Length > 0;
    }

    private string? Validate(string productName, bool enabled, string value) =>
        !enabled ? null :
        !Uri.TryCreate(value, UriKind.Absolute, out var callback) ? $"The {productName} callback must be an absolute URL." :
        !development && callback.Scheme != Uri.UriSchemeHttps ? $"The {productName} callback must use HTTPS outside Development." : null;
}
