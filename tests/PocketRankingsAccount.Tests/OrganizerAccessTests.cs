using System.Security.Cryptography;
using PocketRankingsAccount.Models;
using PocketRankingsAccount.Services;

namespace PocketRankingsAccount.Tests;

public sealed class OrganizerAccessTests
{
    [Theory]
    [InlineData("https://room.example.test", "https://room.example.test/organizer-access/complete", true)]
    [InlineData("https://room.example.test", "https://evil.example.test/organizer-access/complete", false)]
    [InlineData("https://room.example.test", "https://room.example.test/player-access/complete", false)]
    [InlineData("https://room.example.test", "https://room.example.test/organizer-access/complete?redirect=evil", false)]
    [InlineData("http://room.example.test", "http://room.example.test/organizer-access/complete", false)]
    public void OrganizerCallbackIsExactAndHttps(string origin, string callback, bool expected)
    {
        Assert.Equal(expected, OrganizerAccessContract.ValidCallback(new(origin, callback, 1), false));
    }

    [Fact]
    public void PrivateGatewayCannotBeThePublicAccountHost()
    {
        Assert.True(OrganizerAccessContract.ValidPrivateGatewayHost("check.example.test", "https://account.example.test", false));
        Assert.False(OrganizerAccessContract.ValidPrivateGatewayHost("account.example.test", "https://account.example.test", false));
        Assert.False(OrganizerAccessContract.ValidPrivateGatewayHost("*", "https://account.example.test", false));
        Assert.False(OrganizerAccessContract.ValidPrivateGatewayHost("check.example.test", "http://account.example.test", false));
    }

    [Fact]
    public void SignedDecisionBindsAllFieldsAndRefusesOtherKeys()
    {
        using var rsa = RSA.Create(2048);
        using var other = RSA.Create(2048);
        var now = DateTimeOffset.UtcNow;
        var request = new OrganizerAccessRequest("room-one", Guid.NewGuid(), Guid.NewGuid(), 3, Guid.NewGuid(), now.ToUnixTimeSeconds(), Guid.NewGuid());
        var publicKey = rsa.ExportSubjectPublicKeyInfoPem();
        var signature = Convert.ToBase64String(rsa.SignData(OrganizerAccessContract.Canonical(request), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        Assert.True(OrganizerAccessContract.Verify(request,signature,publicKey,now));
        Assert.False(OrganizerAccessContract.Verify(request with { Installation="room-two" }, signature,publicKey,now));
        Assert.False(OrganizerAccessContract.Verify(request with { KeyId=Guid.NewGuid() }, signature,publicKey,now));
        Assert.False(OrganizerAccessContract.Verify(request with { PersonId=Guid.NewGuid() }, signature,publicKey,now));
        Assert.False(OrganizerAccessContract.Verify(request with { HandoffId=Guid.NewGuid() }, signature,publicKey,now));
        Assert.False(OrganizerAccessContract.Verify(request with { Generation=4 }, signature,publicKey,now));
        Assert.False(OrganizerAccessContract.Verify(request with { Nonce=Guid.NewGuid() }, signature,publicKey,now));
        Assert.False(OrganizerAccessContract.Verify(request,signature,other.ExportSubjectPublicKeyInfoPem(),now));
        Assert.False(OrganizerAccessContract.Verify(request,signature,rsa.ExportPkcs8PrivateKeyPem(),now));
        Assert.False(OrganizerAccessContract.Verify(request,signature,publicKey,now.AddSeconds(31)));
        Assert.False(OrganizerAccessContract.Verify(request,signature,publicKey,now.AddSeconds(-6)));
    }

    [Theory]
    [InlineData("one", true)]
    [InlineData("room-one", true)]
    [InlineData("room.ONE", false)]
    [InlineData("room/one", false)]
    [InlineData("-one", false)]
    public void InstallationIsCanonical(string input,bool expected) =>
        Assert.Equal(expected,OrganizerAccessContract.ValidInstallation(input));
}
