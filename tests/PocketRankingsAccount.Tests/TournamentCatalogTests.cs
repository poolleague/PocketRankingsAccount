using Microsoft.Extensions.Configuration;
using PocketRankingsAccount.Services;

namespace PocketRankingsAccount.Tests;

public sealed class TournamentCatalogTests
{
    [Theory]
    [InlineData("https://room-one.tournament.example.test",true)]
    [InlineData("https://room-one.tournament.example.test/",true)]
    [InlineData("http://room-one.tournament.example.test",false)]
    [InlineData("https://room-two.tournament.example.test",false)]
    [InlineData("https://room-one.tournament.example.test.evil.test",false)]
    [InlineData("https://room-one.tournament.example.test/?next=x",false)]
    [InlineData("https://room-one.tournament.example.test/private",false)]
    [InlineData("https://user@room-one.tournament.example.test",false)]
    public void PublicOriginBelongsToExactReadyInstallationSlug(string origin,bool expected)
    {
        Assert.Equal(expected,Options().TryOrigin("room-one",origin,out _));
    }

    [Theory]
    [InlineData("Fictional Pool Room",true)]
    [InlineData("",false)]
    [InlineData("    ",false)]
    [InlineData("<script>",false)]
    [InlineData("Room\nAnother",false)]
    public void ListingNameIsBoundedPublicText(string name,bool expected)=>Assert.Equal(expected,TournamentCatalogOptions.ValidName(name));

    [Fact]
    public void CatalogIsDisabledUnlessExplicitlyConfigured()
    {
        var disabled=new TournamentCatalogOptions(new ConfigurationBuilder().Build());
        Assert.False(disabled.Enabled);
        Assert.False(disabled.TryOrigin("room-one","https://room-one.tournament.example.test",out _));
        Assert.Throws<InvalidOperationException>(()=>Options("*.example.test"));
    }

    [Fact]
    public void SlugAndSearchRejectNonCanonicalAndOversizedInput()
    {
        Assert.True(TournamentCatalogOptions.ValidSlug("room-one"));
        Assert.False(TournamentCatalogOptions.ValidSlug("room/one"));
        Assert.False(TournamentCatalogOptions.ValidSlug("Room-one"));
        Assert.False(TournamentCatalogOptions.ValidSearch(new string('x',81)));
        Assert.False(TournamentCatalogOptions.ValidSearch("room\n"));
    }

    private static TournamentCatalogOptions Options(string domain="tournament.example.test")=>
        new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        {
            ["TournamentCatalog:Enabled"]="true",["TournamentCatalog:PublicDomain"]=domain
        }).Build());
}
