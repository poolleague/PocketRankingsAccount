using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PocketRankingsAccount.Services;

namespace PocketRankingsAccount.Tests;

public sealed class ProductionHostingSecurityTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("0.0.0.0")]
    [InlineData("::")]
    [InlineData("192.0.2.0/24")]
    [InlineData("not-an-address")]
    public void RejectsAmbiguousOrMissingProxy(string? proxy) =>
        Assert.Throws<InvalidOperationException>(() => ProductionHostingSecurity.ParseTrustedProxy(proxy));

    [Theory]
    [InlineData(null)]
    [InlineData("*")]
    [InlineData("*.example.test")]
    [InlineData("https://example.test")]
    public void RejectsWildcardOrMissingHostAllowlist(string? hosts) =>
        Assert.Throws<InvalidOperationException>(() => ProductionHostingSecurity.ValidateAllowedHosts(hosts));

    [Fact]
    public void ExplicitProxyAndHostsAreAccepted()
    {
        Assert.Equal("192.0.2.10", ProductionHostingSecurity.ParseTrustedProxy("192.0.2.10").ToString());
        ProductionHostingSecurity.ValidateAllowedHosts("product.example.test;other.example.test");
    }

    [Fact]
    public void HashKeysMustBeSufficientAndDifferent()
    {
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["first"] = key,
            ["second"] = key + "\n",
            ["short"] = "invalid",
            ["weak"] = Convert.ToBase64String(new byte[32])
        }).Build();
        Assert.Throws<InvalidOperationException>(() => ProductionHostingSecurity.RequireHashKey(config, "missing"));
        Assert.Throws<InvalidOperationException>(() => ProductionHostingSecurity.RequireHashKey(config, "short"));
        Assert.Throws<InvalidOperationException>(() => ProductionHostingSecurity.RequireHashKey(config, "weak"));
        Assert.Throws<InvalidOperationException>(() => ProductionHostingSecurity.RequireDistinctHashKeys(config, "first", "second"));
        config["second"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        ProductionHostingSecurity.RequireDistinctHashKeys(config, "first", "second");
    }

    [Fact]
    public void RsaConsumersNeverAcceptPrivateOrUndersizedKeys()
    {
        using var rsa = RSA.Create(2048);
        using var weak = RSA.Create(1024);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["public"] = rsa.ExportSubjectPublicKeyInfoPem(),
            ["private"] = rsa.ExportPkcs8PrivateKeyPem(),
            ["weak"] = weak.ExportSubjectPublicKeyInfoPem()
        }).Build();
        ProductionHostingSecurity.RequireRsaKey(config, "public", privateKey: false);
        ProductionHostingSecurity.RequireRsaKey(config, "private", privateKey: true);
        Assert.Throws<InvalidOperationException>(() => ProductionHostingSecurity.RequireRsaKey(config, "private", privateKey: false));
        Assert.Throws<InvalidOperationException>(() => ProductionHostingSecurity.RequireRsaKey(config, "public", privateKey: true));
        Assert.Throws<InvalidOperationException>(() => ProductionHostingSecurity.RequireRsaKey(config, "weak", privateKey: false));
    }

    [Fact]
    public async Task EncryptedRingPreservesSessionsAcrossRestartAndSeparatesInstallations()
    {
        var temporary = Directory.CreateTempSubdirectory("pr-hosting-test-");
        try
        {
            var ring = temporary.CreateSubdirectory("ring");
            var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            var firstCertificate = CreateCertificate(temporary, "first", password);
            var secondCertificate = CreateCertificate(temporary, "second", password);

            var firstBuilder = Builder(ring, firstCertificate, password, "fixture-one");
            using var firstSecurity = ProductionHostingSecurity.Configure(firstBuilder, "fictional-product");
            string protectedValue;
            await using (var firstApp = firstBuilder.Build())
            {
                ProductionHostingSecurity.VerifyKeyRing(firstApp.Services);
                protectedValue = Protector(firstApp.Services).Protect("fictional-session");
            }

            var keyFiles = ring.GetFiles("key-*.xml");
            Assert.NotEmpty(keyFiles);
            Assert.All(keyFiles, file =>
                Assert.Contains(XDocument.Load(file.FullName).Descendants(), node => node.Name.LocalName == "encryptedSecret"));

            // The same installation and mounted key ring preserve previously protected data after process recreation.
            var restartBuilder = Builder(ring, firstCertificate, password, "fixture-one");
            using var restartSecurity = ProductionHostingSecurity.Configure(restartBuilder, "fictional-product");
            await using (var restartApp = restartBuilder.Build())
            {
                ProductionHostingSecurity.VerifyKeyRing(restartApp.Services);
                Assert.Equal("fictional-session", Protector(restartApp.Services).Unprotect(protectedValue));
            }

            var wrongBuilder = Builder(ring, firstCertificate, password, "fixture-two");
            using var wrongSecurity = ProductionHostingSecurity.Configure(wrongBuilder, "fictional-product");
            await using (var wrongApp = wrongBuilder.Build())
            {
                ProductionHostingSecurity.VerifyKeyRing(wrongApp.Services);
                Assert.Throws<CryptographicException>(() => Protector(wrongApp.Services).Unprotect(protectedValue));
            }

            // During certificate overlap the new protector can decrypt old key files; the old key was not copied.
            var rotatedBuilder = Builder(ring, secondCertificate, password, "fixture-one");
            rotatedBuilder.Configuration["Deployment:DataProtectionPreviousCertificatePath"] = firstCertificate;
            rotatedBuilder.Configuration["Deployment:DataProtectionPreviousCertificatePassword"] = password;
            using var rotatedSecurity = ProductionHostingSecurity.Configure(rotatedBuilder, "fictional-product");
            await using var rotatedApp = rotatedBuilder.Build();
            ProductionHostingSecurity.VerifyKeyRing(rotatedApp.Services);
            Assert.Equal("fictional-session", Protector(rotatedApp.Services).Unprotect(protectedValue));

            var missingPreviousBuilder = Builder(ring, secondCertificate, password, "fixture-one");
            using var missingPreviousSecurity = ProductionHostingSecurity.Configure(missingPreviousBuilder, "fictional-product");
            await using var missingPreviousApp = missingPreviousBuilder.Build();
            Assert.Throws<InvalidOperationException>(() => ProductionHostingSecurity.VerifyKeyRing(missingPreviousApp.Services));
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    [Fact]
    public void RejectsPlaintextRingAndAbsentCertificate()
    {
        var temporary = Directory.CreateTempSubdirectory("pr-hosting-negative-");
        try
        {
            var ring = temporary.CreateSubdirectory("ring");
            var invalidCert = Path.Combine(temporary.FullName, "absent.pfx");
            var builder = Builder(ring, invalidCert, "fictional", "fixture-one");
            Assert.Throws<InvalidOperationException>(() => ProductionHostingSecurity.Configure(builder, "fictional-product"));
            File.WriteAllText(Path.Combine(ring.FullName, "key-fictional.xml"), "<key><descriptor><masterKey>fictional</masterKey></descriptor></key>");
            using var rsa = RSA.Create(2048);
            var validCert = CreateCertificate(temporary, "valid", "fictional");
            builder.Configuration["Deployment:DataProtectionCertificatePath"] = validCert;
            Assert.Throws<InvalidOperationException>(() => ProductionHostingSecurity.Configure(builder, "fictional-product"));
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    // Creates test-only certificate material in the owned temporary directory.
    private static string CreateCertificate(DirectoryInfo temporary, string name, string password)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest($"CN={name}.example.test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-2), DateTimeOffset.UtcNow.AddDays(1));
        var path = Path.Combine(temporary.FullName, name + ".pfx");
        File.WriteAllBytes(path, cert.Export(X509ContentType.Pfx, password));
        return path;
    }

    private static WebApplicationBuilder Builder(DirectoryInfo ring, string cert, string password, string instance)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AllowedHosts"] = "fixture.example.test",
            ["Deployment:TrustedProxyAddress"] = "192.0.2.10",
            ["Deployment:InstanceId"] = instance,
            ["Deployment:DataProtectionKeyRingPath"] = ring.FullName,
            ["Deployment:DataProtectionCertificatePath"] = cert,
            ["Deployment:DataProtectionCertificatePassword"] = password
        });
        return builder;
    }

    private static IDataProtector Protector(IServiceProvider services) =>
        services.GetRequiredService<IDataProtectionProvider>().CreateProtector("fixture-cookie");
}
