using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using PocketRankingsAccount.Models;
using PocketRankingsAccount.Services;

namespace PocketRankingsAccount.Tests;

public sealed class BillingTests
{
    private static BillingOptions Options(string mode="fixture",string origin="https://account.example.test",string? key=null,string? webhookVersion=null)
    {
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["Billing:Mode"]=mode,["Account:PublicOrigin"]=origin,["Billing:TournamentDomain"]="tournament.example.test",
            ["Billing:ReferenceKey"]=Convert.ToBase64String(Enumerable.Repeat((byte)9,32).ToArray()),
            ["Billing:StripeTestKey"]=key??"sk_test_fictional",["Billing:StripeWebhookSecret"]="whsec_fictional_123456789012345678",
            ["Billing:StripeTestPriceId"]="price_fixture",["Billing:StripeWebhookApiVersion"]=webhookVersion
        }).Build();
        return new(config,new TestEnvironment());
    }

    [Fact] public void DisabledIsDefaultAndLiveCredentialsAreRefused()
    {
        Assert.False(Options("disabled").Enabled);
        Assert.Throws<InvalidOperationException>(()=>Options("stripe_test",key:"sk_live_fictional"));
        Assert.Throws<InvalidOperationException>(()=>Options("fixture","https://account.pocketrankings.com"));
        Assert.True(Options("stripe_test").Enabled);
    }

    [Theory]
    [InlineData("rk_test_fictional", true)]
    [InlineData("rkcs_test_fictional", true)]
    [InlineData("rk_live_fictional", false)]
    [InlineData("rkcs_live_fictional", false)]
    [InlineData("rkcs_test_", false)]
    [InlineData("rkcs_test_fictional ", false)]
    public void StripeKeysAcceptOnlySupportedTestCredentials(string key, bool accepted)
    {
        if (accepted)
            Assert.True(Options("stripe_test", key: key).Enabled);
        else
            Assert.Throws<InvalidOperationException>(() => Options("stripe_test", key: key));
    }
    [Fact]
    public void StripeWebhookVersionIsIndependentOfThePinnedApiReadVersion()
    {
        Assert.Equal(StripeTestPaymentProvider.ApiVersion, Options("stripe_test").StripeWebhookApiVersion);
        Assert.Equal(StripeTestPaymentProvider.ClaimableWebhookApiVersion,
            Options("stripe_test", webhookVersion: StripeTestPaymentProvider.ClaimableWebhookApiVersion).StripeWebhookApiVersion);
        Assert.Throws<InvalidOperationException>(() => Options("stripe_test", webhookVersion: "unsupported"));
    }

    [Theory]
    [InlineData("room-one",true)]
    [InlineData("test",false)]
    [InlineData("www",false)]
    [InlineData("room.one",false)]
    [InlineData("-room",false)]
    [InlineData("xn--room",false)]
    [InlineData("123",true)]
    public void SlugsRequireSafeUniqueDnsLabels(string value,bool expected)=>Assert.Equal(expected,BillingOptions.ValidSlug(value));

    [Fact] public void ProtectedReferencesAreRandomizedAuthenticatedAndScoped()
    {
        var protector=new BillingReferenceProtector(Options());
        const string value="sub_fictional_fixture";
        var first=protector.Protect("subscription",value);
        var second=protector.Protect("subscription",value);
        Assert.NotEqual(first,second);Assert.DoesNotContain(value,first);
        Assert.Equal(value,protector.Unprotect("subscription",first));
        Assert.ThrowsAny<CryptographicException>(()=>protector.Unprotect("customer",first));
        Assert.NotEqual(protector.Hash("event",value),protector.Hash("invoice",value));
    }

    private static string Sign(byte[] body,string secret,DateTimeOffset at)
    {
        var prefix=Encoding.UTF8.GetBytes(at.ToUnixTimeSeconds()+".");
        return "t="+at.ToUnixTimeSeconds()+",v1="+Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret),prefix.Concat(body).ToArray())).ToLowerInvariant();
    }

    [Fact] public void WebhookRequiresExactRawBodyFreshTimestampAndSignature()
    {
        var options=Options("stripe_test");var now=DateTimeOffset.UtcNow;var body=Encoding.UTF8.GetBytes("{\"test\":true}");
        var signature=Sign(body,options.WebhookSecret,now);
        Assert.True(BillingWebhookSignature.Verify(body,signature,options.WebhookSecret,now));
        Assert.False(BillingWebhookSignature.Verify(Encoding.UTF8.GetBytes("{\"test\":false}"),signature,options.WebhookSecret,now));
        Assert.False(BillingWebhookSignature.Verify(body,signature,options.WebhookSecret,now.AddMinutes(6)));
        Assert.False(BillingWebhookSignature.Verify(body,"t=1,"+signature,options.WebhookSecret,now));
        Assert.False(BillingWebhookSignature.Verify(body,signature,"whsec_unrelated_key_123456789",now));
    }

    [Fact] public async Task FixtureCheckoutIsLocalAndNoPaymentInstrumentIsNeeded()
    {
        var options=Options();var order=new BillingOrder(Guid.NewGuid(),Guid.NewGuid(),"room-one","fixture","pending",Guid.NewGuid(),25,DateTimeOffset.UtcNow,null);
        var provider=new FixturePaymentProvider(options);
        Assert.StartsWith(options.Origin+"/Account/Billing/Simulate/",(await provider.CheckoutAsync(order,default)).Url);
        var paid=FixturePaymentProvider.Paid(order);
        Assert.Equal(449,paid.Amount);Assert.Equal(order.Id,paid.OrderId);
        Assert.Equal("cancelled",(await provider.CancelAsync(order,default)).Kind);
        Assert.Equal(0,FixturePaymentProvider.Paid(order with {PercentOff=100}).Amount);
    }

    [Fact] public async Task StripeCheckoutUsesOnlyVerifiedFixedTestPriceAndHostedDestination()
    {
        var options=Options("stripe_test");var order=new BillingOrder(Guid.NewGuid(),Guid.NewGuid(),"room-one","stripe_test","pending",null,0,DateTimeOffset.UtcNow,null);
        var calls=new List<string>();
        var factory=new Factory(async request=>{
            calls.Add(request.RequestUri!.AbsolutePath);
            Assert.Equal("api.stripe.com",request.RequestUri.Host);
            Assert.Equal(StripeTestPaymentProvider.ApiVersion,request.Headers.GetValues("Stripe-Version").Single());
            if(request.Method==HttpMethod.Get)return """{"id":"price_fixture","livemode":false,"active":true,"currency":"usd","unit_amount":599,"recurring":{"interval":"month","interval_count":1}}""";
            var form=await request.Content!.ReadAsStringAsync();
            Assert.Contains("mode=subscription",form);
            Assert.Contains("price_fixture",form);
            Assert.DoesNotContain("card_number",form);
            Assert.Contains(order.Id.ToString("D"),form);
            return JsonSerializer.Serialize(new {livemode=false,id="cs_test_fixture",status="open",client_reference_id=order.Id.ToString("D"),url="https://checkout.stripe.com/c/test-fixture"});
        });
        var provider=new StripeTestPaymentProvider(options,factory);
        Assert.Equal("https://checkout.stripe.com/c/test-fixture",(await provider.CheckoutAsync(order,default)).Url);
        Assert.Equal(2,calls.Count);
        var bad=new StripeTestPaymentProvider(options,new Factory(_=>Task.FromResult("""{"id":"price_fixture","livemode":false,"active":true,"currency":"usd","unit_amount":100,"recurring":{"interval":"month","interval_count":1}}""")));
        await Assert.ThrowsAsync<BillingProviderException>(()=>bad.CheckoutAsync(order,default));
    }

    [Fact] public async Task SignedPaidEventRequiresAuthoritativeMatchingTestSubscriptionAndInvoice()
    {
        var options=Options("stripe_test");var order=Guid.NewGuid();var now=DateTimeOffset.UtcNow;
        var envelope=JsonSerializer.SerializeToUtf8Bytes(new {id="evt_fixture",type="invoice.paid",livemode=false,api_version=StripeTestPaymentProvider.ApiVersion,created=now.ToUnixTimeSeconds(),data=new{@object=new{subscription="sub_fixture"}}});
        var snapshot=JsonSerializer.Serialize(new {
            id="sub_fixture",livemode=false,status="active",customer="cus_fixture",metadata=new{pr_order=order.ToString()},
            current_period_end=now.AddDays(30).ToUnixTimeSeconds(),
            items=new{data=new[]{new{quantity=1,price=new{id="price_fixture",currency="usd",unit_amount=599,recurring=new{interval="month",interval_count=1}}}}},
            latest_invoice=new{id="in_fixture",livemode=false,status="paid",currency="usd",amount_paid=599,payment_intent=new{id="pi_fixture"}}
        });
        var provider=new StripeTestPaymentProvider(options,new Factory(_=>Task.FromResult(snapshot)));
        var notice=await provider.ParseEventAsync(envelope,Sign(envelope,options.WebhookSecret,now),default);
        Assert.NotNull(notice);Assert.Equal(order,notice.OrderId);Assert.Equal("paid",notice.Kind);Assert.Equal(599,notice.Amount);
        await Assert.ThrowsAsync<BillingProviderException>(()=>provider.ParseEventAsync(envelope,"t=0,v1=bad",default));
    }

    [Fact]
    public async Task StripeClaimableInvoiceUsesItsSubscriptionParentAndPinnedSnapshot()
    {
        var order = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var options = Options("stripe_test", webhookVersion: StripeTestPaymentProvider.ClaimableWebhookApiVersion);
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            id = "evt_claimable", type = "invoice.paid", livemode = false,
            api_version = StripeTestPaymentProvider.ClaimableWebhookApiVersion, created = now.ToUnixTimeSeconds(),
            data = new { @object = new { parent = new { type = "subscription_details", subscription_details = new { subscription = "sub_fixture" } } } }
        });
        var epoch = now.ToUnixTimeSeconds();
        var signed = Encoding.UTF8.GetBytes($"{epoch}.").Concat(body).ToArray();
        var signature = $"t={epoch},v1={Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(options.WebhookSecret), signed))}";
        var provider = new StripeTestPaymentProvider(options, new Factory(request =>
        {
            Assert.Equal(StripeTestPaymentProvider.ApiVersion, request.Headers.GetValues("Stripe-Version").Single());
            Assert.EndsWith("/subscriptions/sub_fixture", request.RequestUri!.AbsolutePath);
            return Task.FromResult(JsonSerializer.Serialize(new
            {
                id = "sub_fixture", livemode = false, status = "active", customer = "cus_fixture",
                metadata = new { pr_order = order }, current_period_end = now.AddDays(30).ToUnixTimeSeconds(),
                items = new { data = new[] { new { quantity = 1, price = new { id = "price_fixture", currency = "usd", unit_amount = 599, recurring = new { interval = "month", interval_count = 1 } } } } },
                latest_invoice = new { id = "in_fixture", livemode = false, status = "paid", currency = "usd", amount_paid = 449, payment_intent = "pi_fixture" }
            }));
        }));
        var result = await provider.ParseEventAsync(body, signature, default);
        Assert.NotNull(result);
        Assert.Equal("paid", result.Kind);
        Assert.Equal(order, result.OrderId);
        Assert.Equal(449, result.Amount);
    }

    [Fact] public async Task StripeRefundAndCancellationUseExactReferencesAndStableIdempotency()
    {
        var options=Options("stripe_test");var orderId=Guid.NewGuid();var refundId=Guid.NewGuid();
        var order=new BillingOrder(orderId,Guid.NewGuid(),"room-one","stripe_test","active",null,0,DateTimeOffset.UtcNow,DateTimeOffset.UtcNow.AddDays(30),"sub_fixture","cus_fixture");
        var cancelled=false;var calls=0;
        var provider=new StripeTestPaymentProvider(options,new Factory(async request=>{
            calls++;
            if(request.RequestUri!.AbsolutePath.EndsWith("/refunds"))
            {
                Assert.Equal("refund-"+refundId.ToString("N"),request.Headers.GetValues("Idempotency-Key").Single());
                var content=await request.Content!.ReadAsStringAsync();
                Assert.Contains("payment_intent=pi_fixture",content);
                Assert.Contains("amount=599",content);
                return """{"livemode":false,"status":"succeeded"}""";
            }
            if(request.Method==HttpMethod.Delete){cancelled=true;Assert.Contains("prorate=false",request.RequestUri.Query);}
            return JsonSerializer.Serialize(new {id="sub_fixture",livemode=false,status=cancelled?"canceled":"active",metadata=new{pr_order=orderId.ToString()}});
        }));
        Assert.True(await provider.RefundAsync(new(refundId,Guid.NewGuid(),orderId,"pi_fixture",599),default));
        Assert.Equal("cancelled",(await provider.CancelAsync(order,default)).Kind);
        Assert.Equal("cancelled",(await provider.CancelAsync(order,default)).Kind);
        Assert.Equal(4,calls);
    }

    [Fact] public async Task StripeCustomerPortalUsesOnlyTheApprovedProviderOrigin()
    {
        var order=new BillingOrder(Guid.NewGuid(),Guid.NewGuid(),"room-one","stripe_test","active",null,0,DateTimeOffset.UtcNow,null,"sub_fixture","cus_fixture");
        var good=new StripeTestPaymentProvider(Options("stripe_test"),new Factory(_=>Task.FromResult("""{"livemode":false,"url":"https://billing.stripe.com/p/session/fixture"}""")));
        Assert.Equal("https://billing.stripe.com/p/session/fixture",(await good.ManageAsync(order,default))!.Url);
        var bad=new StripeTestPaymentProvider(Options("stripe_test"),new Factory(_=>Task.FromResult("""{"livemode":false,"url":"https://billing.stripe.com.evil.test/session"}""")));
        await Assert.ThrowsAsync<BillingProviderException>(()=>bad.ManageAsync(order,default));
    }
    [Fact] public void BillingRoleUsesOnlyGuardedRegistryTransitions()
    {
        DirectoryInfo? root=new(AppContext.BaseDirectory);
        while(root is not null&&!File.Exists(Path.Combine(root.FullName,"docker-compose.production.yml")))root=root.Parent;
        Assert.NotNull(root);
        var path=Path.Combine(root!.FullName,"src","PocketRankingsAccount","Services");
        var role=File.ReadAllText(Path.Combine(path,"DatabaseRoleSecurity.cs"));
        var schema=File.ReadAllText(Path.Combine(path,"BillingSchema.cs"));
        Assert.Contains("GRANT UPDATE(catalog_listed,catalog_display_name,updated_at) ON data.product_installations",role);
        Assert.Contains("GRANT EXECUTE ON FUNCTION billing.create_installation",role);
        Assert.DoesNotContain("GRANT INSERT(installation_id",role);
        Assert.Contains("SECURITY DEFINER SET search_path=pg_catalog",schema);
        Assert.Contains("billing.managed_installations",schema);
        Assert.Contains("REVOKE ALL ON FUNCTION",schema);
    }
    private sealed class Factory(Func<HttpRequestMessage,Task<string>> response):IHttpClientFactory
    {
        public HttpClient CreateClient(string name)=>new(new Handler(response));
        private sealed class Handler(Func<HttpRequestMessage,Task<string>> response):HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>
                new(HttpStatusCode.OK){Content=new StringContent(await response(request))};
        }
    }
    private sealed class TestEnvironment:IHostEnvironment
    {
        public string EnvironmentName{get;set;}="Production";
        public string ApplicationName{get;set;}="BillingTests";
        public string ContentRootPath{get;set;}=AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider{get;set;}=new NullFileProvider();
    }
}
