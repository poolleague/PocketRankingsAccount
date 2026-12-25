using System.Net.Http.Headers;
using System.Text.Json;
using PocketRankingsAccount.Models;

namespace PocketRankingsAccount.Services;

public interface IPaymentProvider
{
    Task<CheckoutDestination> CheckoutAsync(BillingOrder order,CancellationToken ct);
    Task<ProviderNotice> CancelAsync(BillingOrder order,CancellationToken ct);
    Task<bool> RefundAsync(RefundCommand command,CancellationToken ct);
    Task<CheckoutDestination?> ManageAsync(BillingOrder order,CancellationToken ct);
    Task<ProviderNotice?> ParseEventAsync(byte[] body,string signature,CancellationToken ct);
}

public sealed class BillingProviderException : Exception
{
    public BillingProviderException() : base("The payment provider could not confirm the operation.") {}
}

// Deterministic fixture provider never accesses a payment network and exists only on isolated test origins.
public sealed class FixturePaymentProvider(BillingOptions options) : IPaymentProvider
{
    public Task<CheckoutDestination> CheckoutAsync(BillingOrder order,CancellationToken ct)=>Task.FromResult(new CheckoutDestination(options.Origin+"/Account/Billing/Simulate/"+order.Id.ToString("D")));
    public Task<ProviderNotice> CancelAsync(BillingOrder order,CancellationToken ct)=>Task.FromResult(new ProviderNotice("fixture-cancel-"+order.Id,order.Id,"cancelled",DateTimeOffset.UtcNow,order.SubscriptionReference));
    public Task<bool> RefundAsync(RefundCommand command,CancellationToken ct)=>Task.FromResult(true);
    public Task<CheckoutDestination?> ManageAsync(BillingOrder order,CancellationToken ct)=>Task.FromResult<CheckoutDestination?>(null);
    public Task<ProviderNotice?> ParseEventAsync(byte[] body,string signature,CancellationToken ct)=>Task.FromResult<ProviderNotice?>(null);

    public static ProviderNotice Paid(BillingOrder order)
    {
        var amount=(int)Math.Round(TournamentBillingPlan.MonthlyCents*(100-order.PercentOff)/100m,MidpointRounding.AwayFromZero);
        return new("fixture-paid-"+order.Id,order.Id,"paid",DateTimeOffset.UtcNow,
            "fixture-sub-"+order.Id,"fixture-customer-"+order.Id,"fixture-invoice-"+order.Id,amount>0?"fixture-payment-"+order.Id:null,amount,DateTimeOffset.UtcNow.AddMonths(1));
    }
}

public sealed class DisabledPaymentProvider : IPaymentProvider
{
    public Task<CheckoutDestination> CheckoutAsync(BillingOrder order,CancellationToken ct)=>throw new BillingProviderException();
    public Task<ProviderNotice> CancelAsync(BillingOrder order,CancellationToken ct)=>throw new BillingProviderException();
    public Task<bool> RefundAsync(RefundCommand command,CancellationToken ct)=>throw new BillingProviderException();
    public Task<CheckoutDestination?> ManageAsync(BillingOrder order,CancellationToken ct)=>throw new BillingProviderException();
    public Task<ProviderNotice?> ParseEventAsync(byte[] body,string signature,CancellationToken ct)=>throw new BillingProviderException();
}

// Stripe-hosted test Checkout owns payment instruments. Account receives only signed test events and authoritative API snapshots.
public sealed class StripeTestPaymentProvider(BillingOptions options,IHttpClientFactory clients) : IPaymentProvider
{
    public const string ApiVersion="2024-10-28.acacia";
    public const string ClaimableWebhookApiVersion = "2026-12-16.endive";
    private const string Api="https://api.stripe.com/v1/";

    public async Task<CheckoutDestination> CheckoutAsync(BillingOrder order,CancellationToken ct)
    {
        if(order.CheckoutReference is string savedSession)
        {
            if(!ValidId(savedSession,"cs_test_"))throw new BillingProviderException();
            using var existing=await SendAsync(HttpMethod.Get,"checkout/sessions/"+savedSession,null,null,ct);
            return CheckoutSession(existing.RootElement,order.Id);
        }
        // Stripe idempotency keys have a finite retention window. An unbound old attempt must be reconciled, never recreated.
        if(order.CreatedAt<DateTimeOffset.UtcNow.AddHours(-23))throw new BillingProviderException();
        using var priceDoc=await SendAsync(HttpMethod.Get,"prices/"+options.StripePriceId,null,null,ct);
        ValidatePrice(priceDoc.RootElement);
        var data=new Dictionary<string,string> {
            ["mode"]="subscription",["success_url"]=options.Origin+"/Account/Billing",["cancel_url"]=options.Origin+"/Account/Billing",
            ["client_reference_id"]=order.Id.ToString("D"),["metadata[pr_order]"]=order.Id.ToString("D"),
            ["subscription_data[metadata][pr_order]"]=order.Id.ToString("D"),
            ["line_items[0][price]"]=options.StripePriceId,
            ["line_items[0][quantity]"]="1",["payment_method_types[0]"]="card"
        };
        if(order.CouponId is Guid coupon)
        {
            var couponId="pr_"+coupon.ToString("N");
            JsonDocument couponDoc;
            try{couponDoc=await SendAsync(HttpMethod.Get,"coupons/"+couponId,null,null,ct);}
            catch(BillingProviderException){couponDoc=await SendAsync(HttpMethod.Post,"coupons",new(){
                ["id"]=couponId,["duration"]="once",["percent_off"]=order.PercentOff.ToString(System.Globalization.CultureInfo.InvariantCulture)
            },"coupon-"+coupon.ToString("N"),ct);}
            using(couponDoc)
            {
                var saved=couponDoc.RootElement;
                if(Text(saved,"id")!=couponId||Text(saved,"duration")!="once"||!IsTest(saved)||
                    !saved.TryGetProperty("percent_off",out var percent)||!percent.TryGetDecimal(out var value)||value!=order.PercentOff)
                    throw new BillingProviderException();
            }
            data["discounts[0][coupon]"]=couponId;
        }
        using var result=await SendAsync(HttpMethod.Post,"checkout/sessions",data,"checkout-"+order.Id.ToString("N"),ct);
        return CheckoutSession(result.RootElement,order.Id);
    }

    public async Task<ProviderNotice> CancelAsync(BillingOrder order,CancellationToken ct)
    {
        if(!ValidId(order.SubscriptionReference,"sub_"))throw new BillingProviderException();
        using var current=await SendAsync(HttpMethod.Get,"subscriptions/"+order.SubscriptionReference,null,null,ct);
        if(Order(current.RootElement)!=order.Id)throw new BillingProviderException();
        if(Text(current.RootElement,"status")!="canceled")
        {
            using var result=await SendAsync(HttpMethod.Delete,"subscriptions/"+order.SubscriptionReference+"?invoice_now=false&prorate=false",null,"cancel-"+order.Id.ToString("N"),ct);
            if(Text(result.RootElement,"status")!="canceled"||Order(result.RootElement)!=order.Id)throw new BillingProviderException();
        }
        return new("cancel-"+order.Id,order.Id,"cancelled",DateTimeOffset.UtcNow,order.SubscriptionReference);
    }

    public async Task<bool> RefundAsync(RefundCommand command,CancellationToken ct)
    {
        if(!ValidId(command.PaymentReference,"pi_")||command.Amount<=0)throw new BillingProviderException();
        using var result=await SendAsync(HttpMethod.Post,"refunds",new(){
            ["payment_intent"]=command.PaymentReference,["amount"]=command.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["metadata[pr_refund]"]=command.RequestId.ToString("D")
        },"refund-"+command.RequestId.ToString("N"),ct);
        return Text(result.RootElement,"status")=="succeeded";
    }

    public async Task<CheckoutDestination?> ManageAsync(BillingOrder order,CancellationToken ct)
    {
        if(!ValidId(order.CustomerReference,"cus_"))return null;
        using var result=await SendAsync(HttpMethod.Post,"billing_portal/sessions",new(){
            ["customer"]=order.CustomerReference!,["return_url"]=options.Origin+"/Account/Billing"
        },null,ct);
        return Destination(result.RootElement,"billing.stripe.com");
    }

    // Treat signed events as triggers to fetch the current subscription. A browser redirect can never grant access.
    public async Task<ProviderNotice?> ParseEventAsync(byte[] body,string signature,CancellationToken ct)
    {
        if(!BillingWebhookSignature.Verify(body,signature,options.WebhookSecret,DateTimeOffset.UtcNow))throw new BillingProviderException();
        try
        {
            using var doc=JsonDocument.Parse(body,new JsonDocumentOptions{MaxDepth=32});
            var root=doc.RootElement;
            if (!IsTest(root) || Text(root, "api_version") != options.StripeWebhookApiVersion)
                throw new BillingProviderException();
            var modern = options.StripeWebhookApiVersion == ClaimableWebhookApiVersion;
            var id=Text(root,"id");var type=Text(root,"type");
            if(!ValidId(id,"evt_")||!root.TryGetProperty("created",out var created)||!created.TryGetInt64(out var epoch))throw new BillingProviderException();
            var time=DateTimeOffset.FromUnixTimeSeconds(epoch);
            var item=root.GetProperty("data").GetProperty("object");
            if(type=="checkout.session.expired")
            {
                if(!Guid.TryParse(Text(item,"client_reference_id"),out var order))return null;
                return new(id!,order,"expired",time);
            }
            string? sub=null;bool exception=false;
            switch(type)
            {
                case "checkout.session.completed":
                    sub = Text(item, "subscription");
                    break;
                case "invoice.paid": case "invoice.payment_failed":
                    sub = InvoiceSubscription(item, modern);
                    break;
                case "customer.subscription.updated": case "customer.subscription.deleted": sub=Text(item,"id");break;
                case "charge.refunded": case "charge.dispute.created":
                    exception=true;var charge=item;
                    if (type == "charge.dispute.created" || modern)
                    {
                        // Current charge snapshots omit the invoice reference. Read the pinned charge when needed.
                        var chargeId = Text(item, type == "charge.dispute.created" ? "charge" : "id");
                        if (!ValidId(chargeId, "ch_")) return null;
                        using var ch=await SendAsync(HttpMethod.Get,"charges/"+chargeId,null,null,ct);
                        charge=ch.RootElement.Clone();
                    }
                    var inv=Text(charge,"invoice");if(!ValidId(inv,"in_"))return null;
                    using(var invoice=await SendAsync(HttpMethod.Get,"invoices/"+inv,null,null,ct))sub=Text(invoice.RootElement,"subscription");
                    break;
                default:return null;
            }
            if(!ValidId(sub,"sub_"))return null;
            using var subscription=await SendAsync(HttpMethod.Get,"subscriptions/"+sub+"?expand%5B%5D=latest_invoice.payment_intent",null,null,ct);
            var s=subscription.RootElement;var orderId=Order(s);
            if(orderId is null)return null; // Another Stripe integration may share the test account.
            if(Text(s,"id")!=sub||!IsTest(s))throw new BillingProviderException();
            var status=Text(s,"status");var customer=Text(s,"customer");
            if(exception)return new(id!,orderId.Value,"attention",time,sub,customer);
            if(status=="canceled")return new(id!,orderId.Value,"cancelled",time,sub,customer);
            if(status!="active")return new(id!,orderId.Value,"past_due",time,sub,customer);
            if(!s.TryGetProperty("items",out var items)||!items.TryGetProperty("data",out var entries)||entries.GetArrayLength()!=1)throw new BillingProviderException();
            var line=entries[0];var price=line.GetProperty("price");
            if(Text(price,"id")!=options.StripePriceId||Text(price,"currency")!="usd"||price.GetProperty("unit_amount").GetInt32()!=599||
                Text(price.GetProperty("recurring"),"interval")!="month"||price.GetProperty("recurring").GetProperty("interval_count").GetInt32()!=1||line.GetProperty("quantity").GetInt32()!=1)throw new BillingProviderException();
            var paid=s.GetProperty("latest_invoice");
            if(Text(paid,"status")!="paid"||Text(paid,"currency")!="usd"||!IsTest(paid))return new(id!,orderId.Value,"past_due",time,sub,customer);
            var amount=paid.GetProperty("amount_paid").GetInt32();var invoiceId=Text(paid,"id");
            var period=DateTimeOffset.FromUnixTimeSeconds(s.GetProperty("current_period_end").GetInt64());
            var payment=paid.TryGetProperty("payment_intent",out var pi)?(pi.ValueKind==JsonValueKind.Object?Text(pi,"id"):pi.ValueKind==JsonValueKind.String?pi.GetString():null):null;
            if(amount is <0 or >599||!ValidId(invoiceId,"in_")||(amount>0&&!ValidId(payment,"pi_")))throw new BillingProviderException();
            return new(id!,orderId.Value,"paid",time,sub,customer,invoiceId,payment,amount,period);
        }
        catch(Exception error) when(error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentOutOfRangeException)
        {throw new BillingProviderException();}
    }

    // Stripe's modern invoice event identifies its originating subscription through the parent object.
    private static string? InvoiceSubscription(JsonElement invoice, bool modern)
    {
        if (!modern) return Text(invoice, "subscription");
        if (!invoice.TryGetProperty("parent", out var parent) || Text(parent, "type") != "subscription_details"
            || !parent.TryGetProperty("subscription_details", out var details)) return null;
        return Text(details, "subscription");
    }

    private async Task<JsonDocument> SendAsync(HttpMethod method,string path,Dictionary<string,string>? fields,string? key,CancellationToken ct)
    {
        try
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(12));
            ct=deadline.Token;
            using var client=clients.CreateClient("BillingStripe");
            using var request=new HttpRequestMessage(method,Api+path);
            request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",options.StripeKey);
            request.Headers.Add("Stripe-Version",ApiVersion);
            if(key is not null)request.Headers.Add("Idempotency-Key",key);
            if(fields is not null)request.Content=new FormUrlEncodedContent(fields);
            using var response=await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
            if(!response.IsSuccessStatusCode)throw new BillingProviderException();
            await using var stream=await response.Content.ReadAsStreamAsync(ct);
            using var buffer=new MemoryStream();var data=new byte[8192];
            int read;while((read=await stream.ReadAsync(data,ct))>0){if(buffer.Length+read>524288)throw new BillingProviderException();buffer.Write(data,0,read);}
            var doc=JsonDocument.Parse(buffer.ToArray(),new JsonDocumentOptions{MaxDepth=32});
            if(doc.RootElement.TryGetProperty("livemode",out var live)&&live.ValueKind!=JsonValueKind.False){doc.Dispose();throw new BillingProviderException();}
            return doc;
        }
        catch(Exception error) when(error is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {throw new BillingProviderException();}
    }
    private static CheckoutDestination CheckoutSession(JsonElement item,Guid order)
    {
        var id=Text(item,"id");
        if(!IsTest(item)||!ValidId(id,"cs_test_")||Text(item,"status")!="open"||
            !Guid.TryParse(Text(item,"client_reference_id"),out var ownerOrder)||ownerOrder!=order)
            throw new BillingProviderException();
        return Destination(item,"checkout.stripe.com") with {ProviderSession=id};
    }
    private void ValidatePrice(JsonElement price)
    {
        if(!IsTest(price)||Text(price,"id")!=options.StripePriceId||Text(price,"currency")!="usd"||
            !price.TryGetProperty("active",out var active)||active.ValueKind!=JsonValueKind.True||
            !price.TryGetProperty("unit_amount",out var amount)||!amount.TryGetInt32(out var cents)||cents!=599||
            !price.TryGetProperty("recurring",out var recurring)||Text(recurring,"interval")!="month"||!recurring.TryGetProperty("interval_count",out var interval)||!interval.TryGetInt32(out var count)||count!=1)
            throw new BillingProviderException();
    }
    private static CheckoutDestination Destination(JsonElement item,string host)
    {
        if(!Uri.TryCreate(Text(item,"url"),UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.Host!=host||uri.Port!=443||uri.UserInfo!="")
            throw new BillingProviderException();
        return new(uri.AbsoluteUri);
    }
    private static bool IsTest(JsonElement item)=>item.TryGetProperty("livemode",out var value)&&value.ValueKind==JsonValueKind.False;
    private static string? Text(JsonElement item,string name)=>item.ValueKind==JsonValueKind.Object&&item.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString():null;
    private static Guid? Order(JsonElement item)=>item.TryGetProperty("metadata",out var metadata)&&Guid.TryParse(Text(metadata,"pr_order"),out var id)?id:null;
    private static bool ValidId(string? value,string prefix)=>value is not null&&value.StartsWith(prefix,StringComparison.Ordinal)&&value.Length<=255&&value.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_');
}
