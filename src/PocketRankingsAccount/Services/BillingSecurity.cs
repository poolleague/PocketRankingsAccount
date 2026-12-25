using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using PocketRankingsAccount.Models;

namespace PocketRankingsAccount.Services;

// Keeps paid access disabled by default and restricts both simulated and Stripe test mode to an isolated test hostname.
public sealed class BillingOptions
{
    public string Mode { get; }
    public bool Enabled => Mode != "disabled";
    public bool Fixture => Mode == "fixture";
    public string Origin { get; }
    public string Domain { get; }
    public string StripeKey { get; }
    public string StripePriceId { get; }
    public string StripeWebhookApiVersion { get; }
    public string WebhookSecret { get; }
    public byte[] ReferenceKey { get; }
    private readonly HashSet<Guid> admins = [];
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    { "admin", "account", "api", "www", "mail", "support", "billing", "tournament", "player", "players", "sandbox", "demo", "test", "localhost", "status" };

    public BillingOptions(IConfiguration config, IHostEnvironment environment)
    {
        Mode=(config["Billing:Mode"]??"disabled").Trim().ToLowerInvariant();
        if(Mode is not ("disabled" or "fixture" or "stripe_test")) throw new InvalidOperationException("Unknown billing mode.");
        Origin=(config["Account:PublicOrigin"]??"").TrimEnd('/');
        Domain=(config["Billing:TournamentDomain"]??"tournament.pocketrankings.com").Trim().ToLowerInvariant();
        StripeKey=config["Billing:StripeTestKey"]??"";
        StripePriceId=config["Billing:StripeTestPriceId"]??"";
        StripeWebhookApiVersion=config["Billing:StripeWebhookApiVersion"]??StripeTestPaymentProvider.ApiVersion;
        WebhookSecret=config["Billing:StripeWebhookSecret"]??"";
        ReferenceKey=[];
        if(!Enabled)return;
        if(!Uri.TryCreate(Origin,UriKind.Absolute,out var uri)||uri.AbsolutePath!="/"||uri.Query!=""||uri.Fragment!=""||uri.UserInfo!=""||
            (uri.Scheme!="https" && !(environment.IsDevelopment()&&uri.IsLoopback)) ||
            (!uri.Host.EndsWith(".example.test",StringComparison.OrdinalIgnoreCase)&&!(environment.IsDevelopment()&&uri.IsLoopback)))
            throw new InvalidOperationException("Billing test mode requires an isolated example.test origin or a Development loopback.");
        if(Uri.CheckHostName(Domain)!=UriHostNameType.Dns||!Domain.EndsWith(".example.test",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Billing test mode requires an isolated example.test Tournament domain.");
        try { ReferenceKey=Convert.FromBase64String(config["Billing:ReferenceKey"]??""); }
        catch(FormatException) { throw new InvalidOperationException("Billing reference protection key is invalid."); }
        if(ReferenceKey.Length!=32)throw new InvalidOperationException("Billing reference protection requires a 32-byte key.");
        if(Mode=="stripe_test" && (!ValidStripeTestKey(StripeKey)||
            !WebhookSecret.StartsWith("whsec_",StringComparison.Ordinal)||WebhookSecret.Length<20||!Regex.IsMatch(StripePriceId,"^price_[A-Za-z0-9_]{1,150}$")||
            StripeWebhookApiVersion is not (StripeTestPaymentProvider.ApiVersion or StripeTestPaymentProvider.ClaimableWebhookApiVersion)))
            throw new InvalidOperationException("Stripe test mode requires test-only credentials.");
        foreach(var value in (config["Billing:AdminPersonIds"]??"").Split(';',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
            if(Guid.TryParse(value,out var id))admins.Add(id);else throw new InvalidOperationException("Invalid billing administrator configuration.");
    }

    // Claimable sandbox keys are temporary test credentials and have a distinct restricted prefix.
    private static bool ValidStripeTestKey(string key) =>
        Regex.IsMatch(key, @"\A(?:sk|rk|rkcs)_test_[A-Za-z0-9_]{1,255}\z", RegexOptions.CultureInvariant);
    public bool IsAdmin(Guid person)=>Enabled&&admins.Contains(person);
    public static string Slug(string? value)=>(value??"").Trim().ToLowerInvariant();
    public static bool ValidSlug(string value)=>TournamentCatalogOptions.ValidSlug(value)&&!Reserved.Contains(value)&&!value.StartsWith("xn--",StringComparison.Ordinal);
    public static string Coupon(string? value)=>(value??"").Trim().ToUpperInvariant();
    public static bool ValidCoupon(string value)=>Regex.IsMatch(value,"^[A-Z0-9_-]{5,32}$",RegexOptions.CultureInvariant);
    public string ExpectedOrigin(string slug)=>"https://"+slug+"."+Domain;
}

// References are scoped to Account and encrypted in durable rows; keyed lookup values cannot expose raw provider identifiers.
public sealed class BillingReferenceProtector(BillingOptions options)
{
    public string Hash(string scope,string value)=>Convert.ToHexString(HMACSHA256.HashData(options.ReferenceKey,Encoding.UTF8.GetBytes(scope+"\n"+value))).ToLowerInvariant();
    public string Protect(string scope,string value)
    {
        var plaintext=Encoding.UTF8.GetBytes(value);
        var nonce=RandomNumberGenerator.GetBytes(12);var cipher=new byte[plaintext.Length];var tag=new byte[16];
        using var aes=new AesGcm(options.ReferenceKey,16);
        aes.Encrypt(nonce,plaintext,cipher,tag,Encoding.UTF8.GetBytes(scope));
        return Convert.ToBase64String(nonce.Concat(tag).Concat(cipher).ToArray());
    }
    public string Unprotect(string scope,string value)
    {
        var data=Convert.FromBase64String(value);
        if(data.Length<29||data.Length>4096)throw new CryptographicException("Invalid protected billing reference.");
        var plaintext=new byte[data.Length-28];using var aes=new AesGcm(options.ReferenceKey,16);
        aes.Decrypt(data.AsSpan(0,12),data.AsSpan(28),data.AsSpan(12,16),plaintext,Encoding.UTF8.GetBytes(scope));
        return Encoding.UTF8.GetString(plaintext);
    }
}

// Stripe signs the exact request bytes with the timestamp; malformed, duplicate or stale signature fields fail closed.
public static class BillingWebhookSignature
{
    public static bool Verify(ReadOnlySpan<byte> body,string header,string secret,DateTimeOffset now)
    {
        if(header.Length>4096||body.Length==0||body.Length>131072||secret.Length<20)return false;
        var parts=header.Split(',',StringSplitOptions.TrimEntries);
        var stamps=parts.Where(p=>p.StartsWith("t=",StringComparison.Ordinal)).ToArray();
        if(stamps.Length!=1||!long.TryParse(stamps[0].AsSpan(2),out var epoch)||Math.Abs((decimal)now.ToUnixTimeSeconds()-epoch)>300)return false;
        var prefix=Encoding.UTF8.GetBytes(epoch.ToString(System.Globalization.CultureInfo.InvariantCulture)+".");
        var actual=HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret),prefix.Concat(body.ToArray()).ToArray());
        foreach(var entry in parts.Where(p=>p.StartsWith("v1=",StringComparison.Ordinal)))
        {
            if(entry.Length!=67)continue;
            try { if(CryptographicOperations.FixedTimeEquals(actual,Convert.FromHexString(entry[3..])))return true; }
            catch(FormatException) {}
        }
        return false;
    }
}
