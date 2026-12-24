using System.Text.Json;
using Npgsql;
using PocketRankingsAccount.Models;

namespace PocketRankingsAccount.Services;

public sealed partial class BillingStore
{
    // Codes are keyed lookups. The administrator receives a masked label and bounded redemption inventory.
    public async Task<bool> CreateCouponAsync(Guid admin,BillingCouponInput input,CancellationToken ct)
    {
        var code=BillingOptions.Coupon(input.Code);
        if(!options.IsAdmin(admin)||!BillingOptions.ValidCoupon(code)||input.Percent is <1 or >100||input.Maximum is <1 or >10000||input.ValidDays is <1 or >365)return false;
        await using var c=new NpgsqlConnection(connectionString);await c.OpenAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);
        var id=Guid.NewGuid();
        var inserted=await Execute(c,tx,"INSERT INTO billing.coupons(id,code_hash,hint,percent_off,maximum,expires_at,created_by) VALUES(@id,@hash,@hint,@percent,@max,@end,@admin) ON CONFLICT DO NOTHING",ct,
            ("id",id),("hash",protector.Hash("coupon",code)),("hint","••••"+code[^4..]),("percent",input.Percent),("max",input.Maximum),("end",DateTime.UtcNow.AddDays(input.ValidDays)),("admin",admin));
        if(inserted==0)return false;
        await Audit(c,tx,admin,"billing_admin","coupon_created",id,"Administrator created introductory coupon",ct);await tx.CommitAsync(ct);return true;
    }
    public async Task<bool> DisableCouponAsync(Guid admin,Guid id,CancellationToken ct)
    {
        if(!options.IsAdmin(admin))return false;
        await using var c=new NpgsqlConnection(connectionString);await c.OpenAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);
        if(await Execute(c,tx,"UPDATE billing.coupons SET enabled=false WHERE id=@id AND enabled",ct,("id",id))!=1)return false;
        await Audit(c,tx,admin,"billing_admin","coupon_disabled",id,"Administrator disabled future redemption",ct);await tx.CommitAsync(ct);return true;
    }

    // A stable refund ID supports safe retry after an uncertain provider response. Full refunds use the exact recorded paid amount.
    public async Task<RefundCommand?> BeginRefundAsync(Guid admin,Guid invoice,CancellationToken ct)
    {
        if(!options.IsAdmin(admin))return null;
        await using var c=new NpgsqlConnection(connectionString);await c.OpenAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);
        Guid order;string payment;int amount;
        await using(var cmd=Command(c,tx,"SELECT i.order_id,i.payment_cipher,i.amount-i.refunded FROM billing.invoices i JOIN billing.orders o ON o.id=i.order_id WHERE i.id=@id AND o.provider=@provider AND i.payment_cipher IS NOT NULL AND i.amount>i.refunded AND i.status<>'refunded' FOR UPDATE OF i",("id",invoice),("provider",options.Mode)))
        await using(var r=await cmd.ExecuteReaderAsync(ct)){if(!await r.ReadAsync(ct))return null;order=r.GetGuid(0);payment=protector.Unprotect("payment",r.GetString(1));amount=r.GetInt32(2);}
        var id=await Scalar(c,tx,"SELECT id FROM billing.refunds WHERE invoice_id=@id",ct,("id",invoice)) as Guid? ?? Guid.NewGuid();
        await Execute(c,tx,"INSERT INTO billing.refunds(id,invoice_id,requested_by,amount,status) VALUES(@id,@invoice,@admin,@amount,'pending') ON CONFLICT(invoice_id) DO NOTHING",ct,("id",id),("invoice",invoice),("admin",admin),("amount",amount));
        await Execute(c,tx,"UPDATE billing.invoices SET status='refund_requested' WHERE id=@id",ct,("id",invoice));
        await Audit(c,tx,admin,"billing_admin","refund_requested",invoice,"Administrator confirmed full invoice refund",ct);
        await tx.CommitAsync(ct);return new(id,invoice,order,payment,amount);
    }
    public async Task CompleteRefundAsync(Guid admin,RefundCommand refund,bool success,CancellationToken ct)
    {
        if(!options.IsAdmin(admin))return;
        await using var c=new NpgsqlConnection(connectionString);await c.OpenAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);
        var order=await Order(c,tx,refund.OrderId,true,true,ct);if(order is null)return;
        var changed=await Execute(c,tx,"UPDATE billing.refunds SET status=@status,updated_at=now() WHERE id=@id AND invoice_id=@invoice AND status<>'completed'",ct,
            ("id",refund.RequestId),("invoice",refund.InvoiceId),("status",success?"completed":"attention"));
        if(changed==0)return;
        await Execute(c,tx,"UPDATE billing.invoices SET status=@status,refunded=CASE WHEN @success THEN amount ELSE refunded END WHERE id=@id",ct,
            ("status",success?"refunded":"refund_attention"),("success",success),("id",refund.InvoiceId));
        if(success&&order.Status!="refunded")await Suspend(c,tx,order,"refunded",DateTimeOffset.UtcNow,ct);
        await Audit(c,tx,admin,"billing_admin",success?"refund_completed":"refund_attention",refund.InvoiceId,success?"Provider confirmed refund":"Provider confirmation required",ct);
        await tx.CommitAsync(ct);
    }

    public async Task MarkCancellationAttentionAsync(Guid admin,Guid id,bool confirmed,CancellationToken ct)
    {
        if(!options.IsAdmin(admin))return;
        await using var c=new NpgsqlConnection(connectionString);await c.OpenAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);
        await Execute(c,tx,"UPDATE billing.orders SET decision_code=@code WHERE id=@id",ct,("id",id),("code",confirmed?"refund_cancel_confirmed":"provider_cancel_attention"));
        await Audit(c,tx,admin,"billing_admin",confirmed?"refund_cancel_confirmed":"provider_cancel_attention",id,confirmed?"Recurring subscription cancellation confirmed":"Refund confirmed; recurring subscription cancellation needs attention",ct);
        await tx.CommitAsync(ct);
    }

    // Independent expiration and retention scans remain bounded and preserve legal holds.
    public async Task WorkAsync(CancellationToken ct)
    {
        if(!options.Enabled)return;
        await using var c=new NpgsqlConnection(connectionString);await c.OpenAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);
        var ids=new List<Guid>();
        await using(var cmd=Command(c,tx,"SELECT id FROM billing.orders WHERE provider=@provider AND status='active' AND paid_until<=now() ORDER BY paid_until LIMIT 1 FOR UPDATE SKIP LOCKED",("provider",options.Mode)))
        await using(var r=await cmd.ExecuteReaderAsync(ct)){while(await r.ReadAsync(ct))ids.Add(r.GetGuid(0));}
        foreach(var id in ids)
        {
            var order=await Order(c,tx,id,false,false,ct);
            if(order is not null)await Suspend(c,tx,order,"past_due",order.PaidUntil!.Value,ct);
        }
        var due=new List<Guid>();
        await using(var cmd=Command(c,tx,"SELECT m.order_id FROM data.product_installations i JOIN billing.managed_installations m ON m.installation_id=i.installation_id JOIN billing.orders o ON o.id=m.order_id WHERE i.lifecycle_status='retention_61_days' AND i.deletion_due_at<=now() AND NOT i.legal_hold_active ORDER BY i.deletion_due_at LIMIT 10 FOR UPDATE OF o SKIP LOCKED"))
        await using(var r=await cmd.ExecuteReaderAsync(ct)){while(await r.ReadAsync(ct))due.Add(r.GetGuid(0));}
        foreach(var id in due)await Transition(c,tx,id,"retention_61_days","deletion_due","retention_elapsed",ct);
        if (provisioning.Enabled)
        {
            await tx.CommitAsync(ct);
            return;
        }
        var jobs=new List<(Guid Id,string Slug)>();
        await using(var cmd=Command(c,tx,"SELECT j.order_id,o.slug FROM billing.provisioning_jobs j JOIN billing.orders o ON o.id=j.order_id JOIN data.product_installations i ON i.installation_id=o.id WHERE j.status='queued' AND o.provider=@provider AND o.status='active' AND o.paid_until>now() AND i.lifecycle_status='provisioning_queued' ORDER BY j.updated_at LIMIT 10 FOR UPDATE OF j SKIP LOCKED",("provider",options.Mode)))
        await using(var r=await cmd.ExecuteReaderAsync(ct)){while(await r.ReadAsync(ct))jobs.Add((r.GetGuid(0),r.GetString(1)));}
        foreach(var job in jobs)
        {
            if(!BillingOptions.ValidSlug(job.Slug))continue;
            var plan=JsonSerializer.Serialize(new {installation=job.Id,slug=job.Slug,origin=options.ExpectedOrigin(job.Slug),
                project="tournament-"+job.Slug,database="isolated-per-installation",ingress="dedicated-private",dryRun=true,
                requiredSteps=new[]{"allocate_isolated_resources","migrate","validate","register_public_origin","activate_after_validation"}});
            await Execute(c,tx,"UPDATE billing.provisioning_jobs SET status='dry_run_complete',plan=CAST(@plan AS jsonb),attempts=attempts+1,updated_at=now() WHERE order_id=@id",ct,("plan",plan),("id",job.Id));
            await Audit(c,tx,null,"system","provisioning_plan_validated",job.Id,"Dry-run plan only; infrastructure awaits approved executor",ct);
        }
        await tx.CommitAsync(ct);
    }
}

public sealed class BillingWorker(BillingStore store,BillingOptions options,ILogger<BillingWorker> logger):BackgroundService
{
    // Independent expiry and dry-run scans never create customer infrastructure.
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if(!options.Enabled)return;
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(10));
        do
        {
            try{await store.WorkAsync(stoppingToken);}
            catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){return;}
            catch(Exception){logger.LogWarning("Billing work requires retry; inspect protected status.");}
        } while(await timer.WaitForNextTickAsync(stoppingToken));
    }
}
