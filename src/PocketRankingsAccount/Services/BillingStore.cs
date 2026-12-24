using Npgsql;
using PocketRankingsAccount.Models;

namespace PocketRankingsAccount.Services;

// Account alone coordinates subscription, invoice, entitlement and provisioning state.
public sealed partial class BillingStore(IConfiguration configuration,BillingOptions options,BillingReferenceProtector protector, ProvisioningOptions provisioning)
{
    private readonly string connectionString=configuration.GetConnectionString("PostgresDatabase")!;
    private const string Columns="o.id,o.owner_person_id,o.slug,o.provider,o.status,o.coupon_id,o.percent_off,o.created_at,o.paid_until,o.subscription_cipher,o.customer_cipher,j.status,o.decision_code,o.checkout_cipher";
    private const string From=" FROM billing.orders o LEFT JOIN billing.provisioning_jobs j ON j.order_id=o.id ";

    private static NpgsqlCommand Command(NpgsqlConnection c,NpgsqlTransaction? tx,string sql,params (string Key,object? Value)[] args)
    {
        var command=new NpgsqlCommand(sql,c,tx){CommandTimeout=6};
        foreach(var (key,value) in args)command.Parameters.AddWithValue(key,value??DBNull.Value);
        return command;
    }
    private static async Task<int> Execute(NpgsqlConnection c,NpgsqlTransaction? tx,string sql,CancellationToken ct,params (string,object?)[] args)
    {await using var command=Command(c,tx,sql,args);return await command.ExecuteNonQueryAsync(ct);}
    private static async Task<object?> Scalar(NpgsqlConnection c,NpgsqlTransaction? tx,string sql,CancellationToken ct,params (string,object?)[] args)
    {await using var command=Command(c,tx,sql,args);return await command.ExecuteScalarAsync(ct);}
    private static DateTimeOffset Time(NpgsqlDataReader r,int index)=>new(r.GetDateTime(index),TimeSpan.Zero);
    private BillingOrder ReadOrder(NpgsqlDataReader r,bool secrets=false)=>new(r.GetGuid(0),r.GetGuid(1),r.GetString(2),r.GetString(3),r.GetString(4),
        r.IsDBNull(5)?null:r.GetGuid(5),r.GetInt32(6),Time(r,7),r.IsDBNull(8)?null:Time(r,8),
        secrets&&!r.IsDBNull(9)?protector.Unprotect("subscription",r.GetString(9)):null,
        secrets&&!r.IsDBNull(10)?protector.Unprotect("customer",r.GetString(10)):null,r.IsDBNull(11)?null:r.GetString(11),r.GetString(12),secrets&&!r.IsDBNull(13)?protector.Unprotect("checkout",r.GetString(13)):null,
        provisioning.Enabled && !r.IsDBNull(11) && r.GetString(11)=="ready" && r.GetString(4)=="active"
            && !r.IsDBNull(8) && Time(r,8)>DateTimeOffset.UtcNow ? provisioning.Origin(r.GetString(2)) : null);
    private async Task<BillingOrder?> Order(NpgsqlConnection c,NpgsqlTransaction? tx,Guid id,bool locked,bool secrets,CancellationToken ct,Guid? owner=null)
    {
        var args=new List<(string,object?)>{("id",id)};
        if(owner.HasValue)args.Add(("owner",owner.Value));
        await using var cmd=Command(c,tx,"SELECT "+Columns+From+"WHERE o.id=@id"+(owner.HasValue?" AND o.owner_person_id=@owner":"")+(locked?" FOR UPDATE OF o":""),args.ToArray());
        await using var r=await cmd.ExecuteReaderAsync(ct);return await r.ReadAsync(ct)?ReadOrder(r,secrets):null;
    }
    public async Task<BillingOrder?> GetOwnerOrderAsync(Guid owner,Guid id,CancellationToken ct)
    {
        if(!options.Enabled)return null;
        await using var c=new NpgsqlConnection(connectionString);await c.OpenAsync(ct);
        var order=await Order(c,null,id,false,true,ct,owner);
        return order?.Provider==options.Mode?order:null;
    }
    public async Task<BillingOrder?> GetAdminOrderAsync(Guid id,CancellationToken ct)
    {
        await using var c=new NpgsqlConnection(connectionString);await c.OpenAsync(ct);return await Order(c,null,id,false,true,ct);
    }

    // Reserve a canonical name and coupon capacity before any external operation.
    public async Task<BillingOrder?> ReserveAsync(Guid owner,BillingCheckoutInput input,CancellationToken ct)
    {
        if(!options.Enabled)return null;
        var slug=BillingOptions.Slug(input.InstallationName);var code=BillingOptions.Coupon(input.Coupon);
        if(!BillingOptions.ValidSlug(slug)||code.Length>0&&!BillingOptions.ValidCoupon(code))return null;
        await using var c=new NpgsqlConnection(connectionString);await c.OpenAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);
        if(await Scalar(c,tx,"""
            SELECT p.person_id FROM idn.people p WHERE p.person_id=@owner AND p.is_active
              AND EXISTS(SELECT 1 FROM secu.person_email_contacts e WHERE e.person_record_id=p.id AND e.is_primary AND e.verified_at IS NOT NULL)
            FOR UPDATE OF p
            """,ct,("owner",owner)) is not Guid)return null;
        await Scalar(c,tx,"SELECT pg_advisory_xact_lock(hashtextextended(@slug,593109))",ct,("slug",slug));
        Guid? coupon=null;int percent=0,max=0;
        if(code.Length>0)
        {
            await using var cmd=Command(c,tx,"SELECT id,percent_off,maximum FROM billing.coupons WHERE code_hash=@hash AND enabled AND expires_at>now() FOR UPDATE",("hash",protector.Hash("coupon",code)));
            await using var r=await cmd.ExecuteReaderAsync(ct);if(!await r.ReadAsync(ct))return null;
            coupon=r.GetGuid(0);percent=r.GetInt32(1);max=r.GetInt32(2);
        }
        if(await Scalar(c,tx,"SELECT id FROM billing.orders WHERE slug=@slug AND status<>'expired'",ct,("slug",slug)) is Guid existing)
        {
            var prior=await Order(c,tx,existing,true,true,ct,owner);
            if(prior is not null&&prior.Status=="pending"&&prior.Provider==options.Mode&&prior.CouponId==coupon){await tx.CommitAsync(ct);return prior;}
            return null;
        }
        if(await Scalar(c,tx,"SELECT EXISTS(SELECT 1 FROM data.product_installations WHERE product_type='tournament' AND installation_key=@slug)",ct,("slug",slug)) is true)return null;
        if(Convert.ToInt64(await Scalar(c,tx,"SELECT count(*) FROM billing.orders WHERE owner_person_id=@owner AND status='pending'",ct,("owner",owner)))>=5)return null;
        if(coupon.HasValue&&Convert.ToInt64(await Scalar(c,tx,"SELECT count(*) FROM billing.orders WHERE coupon_id=@coupon AND status<>'expired'",ct,("coupon",coupon.Value)))>=max)return null;
        var id=Guid.NewGuid();
        await Execute(c,tx,"INSERT INTO billing.orders(id,owner_person_id,slug,provider,status,coupon_id,percent_off) VALUES(@id,@owner,@slug,@provider,'pending',@coupon,@percent)",ct,
            ("id",id),("owner",owner),("slug",slug),("provider",options.Mode),("coupon",coupon),("percent",percent));
        await Audit(c,tx,owner,"person","checkout_reserved",id,"Requested Tournament checkout",ct);
        var order=await Order(c,tx,id,false,false,ct);await tx.CommitAsync(ct);return order;
    }

    // Retain only an encrypted checkout reference. Retries retrieve the original provider session rather than creating another subscription.
    public async Task<bool> RecordCheckoutAsync(Guid owner,Guid id,string providerSession,CancellationToken ct)
    {
        if(string.IsNullOrWhiteSpace(providerSession)||providerSession.Length>255)return false;
        await using var c=new NpgsqlConnection(connectionString);await c.OpenAsync(ct);
        var changed=await Execute(c,null,"UPDATE billing.orders SET checkout_hash=@hash,checkout_cipher=@cipher WHERE id=@id AND owner_person_id=@owner AND provider=@provider AND status='pending' AND (checkout_hash IS NULL OR checkout_hash=@hash)",ct,
            ("hash",protector.Hash("checkout",providerSession)),("cipher",protector.Protect("checkout",providerSession)),("id",id),("owner",owner),("provider",options.Mode));
        return changed==1;
    }
    // Dashboard projections are bounded and never expose provider references, contacts, or coupon secrets.
    public async Task<BillingDashboard> DashboardAsync(Guid owner,CancellationToken ct)
    {
        if(!options.Enabled)return new(false,false,options.Domain,[],[]);
        await using var c=new NpgsqlConnection(connectionString);await c.OpenAsync(ct);
        return new(true,options.Fixture,options.Domain,await ListOrders(c,owner,ct),await ListInvoices(c,owner,ct));
    }
    public async Task<BillingAdminPage> AdminAsync(CancellationToken ct)
    {
        await using var c=new NpgsqlConnection(connectionString);await c.OpenAsync(ct);var coupons=new List<BillingCoupon>();
        await using(var cmd=Command(c,null,"SELECT c.id,c.hint,c.percent_off,c.maximum,(SELECT count(*) FROM billing.orders o WHERE o.coupon_id=c.id AND o.status<>'expired'),c.expires_at,c.enabled FROM billing.coupons c ORDER BY c.created_at DESC LIMIT 100"))
        await using(var r=await cmd.ExecuteReaderAsync(ct)){while(await r.ReadAsync(ct))coupons.Add(new(r.GetGuid(0),r.GetString(1),r.GetInt32(2),r.GetInt32(3),(int)r.GetInt64(4),Time(r,5),r.GetBoolean(6)));}
        return new(coupons,await ListOrders(c,null,ct),await ListInvoices(c,null,ct));
    }
    private async Task<List<BillingOrder>> ListOrders(NpgsqlConnection c,Guid? owner,CancellationToken ct)
    {
        var list=new List<BillingOrder>();
        await using var cmd=Command(c,null,"SELECT "+Columns+From+(owner.HasValue?"WHERE o.owner_person_id=@owner ":"")+"ORDER BY o.created_at DESC LIMIT 100",owner.HasValue?[("owner",owner.Value)]:[]);
        await using var r=await cmd.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct))list.Add(ReadOrder(r));return list;
    }
    private static async Task<List<BillingInvoice>> ListInvoices(NpgsqlConnection c,Guid? owner,CancellationToken ct)
    {
        var list=new List<BillingInvoice>();
        await using var cmd=Command(c,null,"SELECT i.id,i.order_id,i.amount,i.refunded,i.paid_at,i.period_end,i.status FROM billing.invoices i JOIN billing.orders o ON o.id=i.order_id "+(owner.HasValue?"WHERE o.owner_person_id=@owner ":"")+"ORDER BY i.paid_at DESC LIMIT 100",owner.HasValue?[("owner",owner.Value)]:[]);
        await using var r=await cmd.ExecuteReaderAsync(ct);while(await r.ReadAsync(ct))list.Add(new(r.GetGuid(0),r.GetGuid(1),r.GetInt32(2),r.GetInt32(3),Time(r,4),Time(r,5),r.GetString(6)));return list;
    }
    private static Task Audit(NpgsqlConnection c,NpgsqlTransaction tx,Guid? actor,string role,string action,Guid target,string reason,CancellationToken ct)=>
        Execute(c,tx,"INSERT INTO data.audit_log(actor_person_id,actor_role,area,action,target_type,target_id,reason,request_id,source) VALUES(@actor,@role,'billing',@action,'billing_record',@target,@reason,@request,'BillingStore')",ct,
            ("actor",actor),("role",role),("action",action),("target",target.ToString("D")),("reason",reason),("request",Guid.NewGuid().ToString("D")));
}
