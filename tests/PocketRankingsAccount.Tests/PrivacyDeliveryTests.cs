using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.FileProviders;
using PocketRankingsAccount.Models;
using PocketRankingsAccount.Services;

namespace PocketRankingsAccount.Tests;

public sealed class PrivacyDeliveryTests
{
    [Fact]
    public void AcknowledgementIsBoundToExactAttemptAndInstallation()
    {
        using var rsa=RSA.Create(2048);
        using var other=RSA.Create(2048);
        var now=DateTimeOffset.UtcNow;
        var claim=new PrivacyDeliveryClaim(Guid.NewGuid(),Guid.NewGuid(),"tournament","room-one",Guid.NewGuid(),
            "https://room-one-private.example.test/internal/privacy/player-data-erasure",Guid.NewGuid(),rsa.ExportSubjectPublicKeyInfoPem(),1);
        var receipt=new PrivacyDeliveryReceipt(claim.Product,claim.Installation,claim.RequestId,claim.AttemptId,
            claim.ReceiptKeyId,true,false,now.ToUnixTimeSeconds(),"");
        receipt=receipt with { Signature=Convert.ToBase64String(rsa.SignData(PrivacyReceiptVerifier.Canonical(receipt),HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1)) };
        Assert.True(PrivacyReceiptVerifier.Verify(claim,receipt,now));
        Assert.False(PrivacyReceiptVerifier.Verify(claim,receipt with { Completed=false },now));
        Assert.False(PrivacyReceiptVerifier.Verify(claim,receipt with { Duplicate=true },now));
        Assert.False(PrivacyReceiptVerifier.Verify(claim,receipt with { AttemptId=Guid.NewGuid() },now));
        Assert.False(PrivacyReceiptVerifier.Verify(claim,receipt with { RequestId=Guid.NewGuid() },now));
        Assert.False(PrivacyReceiptVerifier.Verify(claim,receipt with { Product="player_profile" },now));
        Assert.False(PrivacyReceiptVerifier.Verify(claim,receipt with { Installation="room-two" },now));
        Assert.False(PrivacyReceiptVerifier.Verify(claim,receipt with { KeyId=Guid.NewGuid() },now));
        Assert.False(PrivacyReceiptVerifier.Verify(claim with { ReceiptPublicKeyPem=other.ExportSubjectPublicKeyInfoPem() },receipt,now));
        Assert.False(PrivacyReceiptVerifier.Verify(claim with { ReceiptPublicKeyPem=rsa.ExportPkcs8PrivateKeyPem() },receipt,now));
        Assert.False(PrivacyReceiptVerifier.Verify(claim,receipt,now.AddMinutes(3)));
        Assert.False(PrivacyReceiptVerifier.Verify(claim,receipt,now.AddSeconds(-10)));
    }

    [Theory]
    [InlineData("https://room-private.example.test/internal/privacy/player-data-erasure",true)]
    [InlineData("https://room-private.example.test/internal/privacy/player-data-erasure?redirect=x",false)]
    [InlineData("https://evil.example.test/internal/privacy/player-data-erasure",false)]
    [InlineData("https://room-private.example.test/public",false)]
    [InlineData("http://room-private.example.test/internal/privacy/player-data-erasure",false)]
    [InlineData("https://user@room-private.example.test/internal/privacy/player-data-erasure",false)]
    public void DeliveryDestinationRequiresExactPrivateHostAndPath(string endpoint,bool valid)
    {
        using var rsa=RSA.Create(2048);
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        {
            ["PrivacyDelivery:Enabled"]="true",["PrivacyDelivery:ProfileInstallationKey"]="profile-main",
            ["PrivacyDelivery:StatusHost"]="account-private.example.test",
            ["PrivacyDelivery:AllowedPrivateHosts"]="room-private.example.test",
            ["Account:PublicOrigin"]="https://account.example.test",
            ["AllowedHosts"]="account.example.test;account-private.example.test",
            ["Security:TokenSigningPrivateKeyPem"]=rsa.ExportPkcs8PrivateKeyPem()
        }).Build();
        var options=new PrivacyDeliveryOptions(config,new TestEnvironment());
        Assert.Equal(valid,options.ValidDestination(endpoint));
    }

    private sealed class TestEnvironment:IWebHostEnvironment
    {
        public string EnvironmentName{get;set;}="Production";
        public string ApplicationName{get;set;}="Tests";
        public string ContentRootPath{get;set;}="";
        public IFileProvider ContentRootFileProvider{get;set;}=new NullFileProvider();
        public string WebRootPath{get;set;}="";
        public IFileProvider WebRootFileProvider{get;set;}=new NullFileProvider();
    }
}
