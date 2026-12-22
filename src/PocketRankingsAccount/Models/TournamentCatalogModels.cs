namespace PocketRankingsAccount.Models;

// The public contract deliberately carries only consented display name, installation slug and its canonical HTTPS origin.
public sealed record TournamentCatalogEntry(string Slug,string DisplayName,string Url);
public sealed record TournamentCatalogPage(IReadOnlyList<TournamentCatalogEntry> Entries,string? NextCursor);
public sealed record TournamentOwnerListing(string Slug,string DisplayName,bool Listed,bool CanList);
public sealed record TournamentOwnerListingPage(IReadOnlyList<TournamentOwnerListing> Entries,string? NextCursor,bool Enabled);
public sealed class TournamentListingInput
{
    public string InstallationKey { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public bool Listed { get; set; }
}
