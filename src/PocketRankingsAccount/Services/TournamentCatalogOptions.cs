using System.Text.RegularExpressions;

namespace PocketRankingsAccount.Services;

// Accepts only an exact provisioned HTTPS hostname beneath the approved Tournament domain.
public sealed class TournamentCatalogOptions
{
    public const int PageSize=24;
    public bool Enabled { get; }
    public string Domain { get; }
    public int Port { get; }
    public string PortSuffix => Port==443 ? "" : $":{Port}";

    public TournamentCatalogOptions(IConfiguration configuration)
    {
        Enabled=configuration.GetValue<bool>("TournamentCatalog:Enabled");
        Domain=(configuration["TournamentCatalog:PublicDomain"]??"").Trim().ToLowerInvariant();
        Port=configuration.GetValue("TournamentCatalog:PublicPort",443);
        if(Enabled && (Uri.CheckHostName(Domain)!=UriHostNameType.Dns || !Domain.Contains('.') || Domain.EndsWith('.') || Port is <1 or >65535))
            throw new InvalidOperationException("Tournament catalog requires an exact public Tournament DNS domain and HTTPS port.");
    }

    public static bool ValidSlug(string? slug) => slug is not null &&
        Regex.IsMatch(slug,"^[a-z0-9][a-z0-9-]{1,38}[a-z0-9]$",RegexOptions.CultureInvariant);
    public static bool ValidName(string? name) => name is not null && name.Trim().Length is >=2 and <=100 &&
        !name.Any(char.IsControl) && !name.Contains('<') && !name.Contains('>');
    public static bool ValidSearch(string? search) => search is null || (search.Length<=80 && !search.Any(char.IsControl));

    public string ExpectedOrigin(string slug) => $"https://{slug}.{Domain}{PortSuffix}";

    // A registry row cannot turn a public catalog into an arbitrary redirect even if its origin is malformed.
    public bool TryOrigin(string slug,string? stored,out string origin)
    {
        origin="";
        if(!Enabled || !ValidSlug(slug) || !Uri.TryCreate(stored,UriKind.Absolute,out var uri) ||
            uri.Scheme!=Uri.UriSchemeHttps || uri.AbsolutePath!="/" || uri.Query!="" || uri.Fragment!="" || uri.UserInfo!="" ||
            uri.Host!=$"{slug}.{Domain}" || uri.Port!=Port) return false;
        origin=ExpectedOrigin(slug);
        return string.Equals(stored,origin,StringComparison.Ordinal) || string.Equals(stored,origin+"/",StringComparison.Ordinal);
    }
}
