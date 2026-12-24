using Npgsql;
using PocketRankingsAccount.Models;

namespace PocketRankingsAccount.Services;

public sealed partial class BillingStore
{
    // Webhook evidence, invoice, paid access and the protected provisioning queue are one transaction.
    public async Task<bool> ApplyAsync(ProviderNotice notice,CancellationToken ct)
    {
        if(!options.Enabled||notice.EventId.Length is <1 or >256||notice.Kind is not ("paid" or "past_due" or "cancelled" or "attention" or "expired"))return false;
        if(notice.Kind=="paid"&&(notice.Subscription is null||notice.Invoice is null||notice.PaidUntil is null||notice.Amount is <0 or >599||
            notice.PaidUntil<=DateTimeOffset.UtcNow||notice.PaidUntil>DateTimeOffset.UtcNow.AddDays(40)||(notice.Amount>0&&notice.Payment is null)))return false;
        await using var c=new NpgsqlConnection(connectionString);await c.OpenAsync(ct);await using var tx=await c.BeginTransactionAsync(ct);
        var order=await Order(c,tx,notice.OrderId,true,true,ct);
        if(order is null||order.Provider!=options.Mode)return false;
        if(order.SubscriptionReference is not null&&notice.Subscription!=order.SubscriptionReference&&notice.Kind!="expired")return false;
        var added=await Execute(c,tx,"INSERT INTO billing.events(event_hash,order_id,kind,occurred_at) VALUES(@hash,@id,@kind,@at) ON CONFLICT DO NOTHING",ct,
            ("hash",protector.Hash("event",notice.EventId)),("id",order.Id),("kind",notice.Kind),("at",notice.ObservedAt.UtcDateTime));
        if(added==0){await tx.CommitAsync(ct);return true;}
        var last=await Scalar(c,tx,"SELECT last_event_at FROM billing.orders WHERE id=@id",ct,("id",order.Id));
        if(notice.Kind=="paid"&&last is DateTime lastTime&&notice.ObservedAt.UtcDateTime<lastTime){await tx.CommitAsync(ct);return true;}
        if(order.Status is "cancelled" or "refunded" or "attention" or "expired")
        {await tx.CommitAsync(ct);return true;}
        if(notice.Kind=="expired")
        {
            if(order.Status=="pending")await Execute(c,tx,"UPDATE billing.orders SET status='expired',updated_at=now(),last_event_at=@at WHERE id=@id",ct,("id",order.Id),("at",notice.ObservedAt.UtcDateTime));
        }
        else if(notice.Kind=="paid")
        {
            var invoiceHash=protector.Hash("invoice",notice.Invoice!);
            var known=await Scalar(c,tx,"SELECT order_id FROM billing.invoices WHERE provider_invoice_hash=@hash",ct,("hash",invoiceHash));
            if(known is Guid knownOrder&&knownOrder!=order.Id)return false;
            var expected=order.PaidUntil is null?(int)Math.Round(599*(100-order.PercentOff)/100m,MidpointRounding.AwayFromZero):599;
            if(known is null&&Math.Abs(notice.Amount-expected)>1)return false;
            var paid=notice.PaidUntil!.Value;
            if(order.PaidUntil.HasValue&&paid<order.PaidUntil.Value){await tx.CommitAsync(ct);return true;}
            await Execute(c,tx,"""
                INSERT INTO billing.invoices(id,order_id,provider_invoice_hash,payment_cipher,amount,paid_at,period_end)
                VALUES(@id,@order,@hash,@payment,@amount,@at,@end) ON CONFLICT(provider_invoice_hash) DO NOTHING
                """,ct,("id",Guid.NewGuid()),("order",order.Id),("hash",invoiceHash),
                ("payment",notice.Payment is null?null:protector.Protect("payment",notice.Payment)),("amount",notice.Amount),("at",notice.ObservedAt.UtcDateTime),("end",paid.UtcDateTime));
            await Execute(c,tx,"""
                UPDATE billing.orders SET status='active',paid_until=@end,last_event_at=@at,updated_at=now(),decision_code='',
                  subscription_hash=@hash,subscription_cipher=@sub,customer_cipher=COALESCE(@customer,customer_cipher)
                WHERE id=@id
                """,ct,("id",order.Id),("end",paid.UtcDateTime),("at",notice.ObservedAt.UtcDateTime),
                ("hash",protector.Hash("subscription",notice.Subscription!)),("sub",protector.Protect("subscription",notice.Subscription!)),
                ("customer",notice.Customer is null?null:protector.Protect("customer",notice.Customer)));
            if(!await Fulfill(c,tx,order,ct))
                await Execute(c,tx,"UPDATE billing.orders SET status='attention',decision_code='installation_conflict' WHERE id=@id",ct,("id",order.Id));
            await RefreshEntitlement(c,tx,order.Owner,ct);
            await Audit(c,tx,null,"system","payment_confirmed",order.Id,"Verified provider payment",ct);
        }
        else await Suspend(c,tx,order,notice.Kind,notice.ObservedAt,ct);
        await tx.CommitAsync(ct);return true;
    }

    // Registry state follows the existing lifecycle without treating a dry-run plan as provisioned infrastructure.
    private async Task<bool> Fulfill(NpgsqlConnection c,NpgsqlTransaction tx,BillingOrder order,CancellationToken ct)
    {
        var current=await Scalar(c,tx,"SELECT i.lifecycle_status FROM data.product_installations i JOIN billing.managed_installations m ON m.installation_id=i.installation_id WHERE m.order_id=@id",ct,("id",order.Id));
        if(current is null)
        {
            if(await Scalar(c,tx,"SELECT billing.create_installation(@id)",ct,("id",order.Id)) is not true)return false;
            await Transition(c,tx,order.Id,"purchase_confirmed","entitlement_recorded","entitlement_recorded",ct);
            await Transition(c,tx,order.Id,"entitlement_recorded","provisioning_queued",provisioning.Enabled?"queued_host":"queued_dry_run",ct);
            await Execute(c,tx,"INSERT INTO billing.provisioning_jobs(order_id,status) VALUES(@id,'queued') ON CONFLICT DO NOTHING",ct,("id",order.Id));
        }
        else if(current is string state&&state=="retention_61_days")
        {
            var eligible=await Scalar(c,tx,"SELECT deletion_due_at>now() AND NOT legal_hold_active FROM data.product_installations WHERE installation_id=@id",ct,("id",order.Id));
            var resume=await Scalar(c,tx,"SELECT resume_state FROM billing.orders WHERE id=@id",ct,("id",order.Id)) as string;
            if(eligible is not true||resume is not ("ready" or "provisioning_queued"))return false;
            await Transition(c,tx,order.Id,state,resume,"payment_recovered",ct);
            if (resume == "provisioning_queued")
                await Execute(c, tx, """
                    UPDATE billing.provisioning_jobs SET status='queued',execution_attempts=0,retry_at=now(),
                        lease_hash=NULL,lease_until=NULL,failure_code='',updated_at=now()
                    WHERE order_id=@id AND status IN ('cancelled','suspending','retained','attention','dry_run_complete')
                    """, ct, ("id", order.Id));
        }
        else if(current is not ("ready" or "provisioning_queued" or "infrastructure_created" or "migrating" or "validating"))return false;
        return true;
    }

    private static async Task Transition(NpgsqlConnection c,NpgsqlTransaction tx,Guid id,string from,string to,string reason,CancellationToken ct,DateTimeOffset? at=null)
    {
        if(await Scalar(c,tx,"SELECT billing.transition_installation(@id,@from,@to,@reason,CAST(@at AS timestamptz))",ct,
            ("id",id),("from",from),("to",to),("reason",reason),("at",at?.UtcDateTime)) is not true)
            throw new InvalidOperationException("Installation transition conflict.");
    }
    // Serializes the per-owner aggregate while preserving legacy beta and manual entitlements.
    private static async Task RefreshEntitlement(NpgsqlConnection c,NpgsqlTransaction tx,Guid owner,CancellationToken ct)
    {
        await Scalar(c,tx,"SELECT pg_advisory_xact_lock(hashtextextended(@owner,593110))",ct,("owner",owner.ToString("D")));
        var end=await Scalar(c,tx,"SELECT max(paid_until) FROM billing.orders WHERE owner_person_id=@owner AND status='active' AND paid_until>now()",ct,("owner",owner));
        if(end is DateTime paid)
            await Execute(c,tx,"""
                INSERT INTO idn.entitlements(id,person_id,product_type,tier,source,granted_at,expires_at)
                VALUES(nextval('idn.entitlements_id_seq'),@owner,'tournament','standard','purchase',now(),@end)
                ON CONFLICT(person_id,product_type) DO UPDATE SET expires_at=EXCLUDED.expires_at WHERE idn.entitlements.source='purchase'
                """,ct,("owner",owner),("end",paid));
        else await Execute(c,tx,"UPDATE idn.entitlements SET expires_at=now() WHERE person_id=@owner AND product_type='tournament' AND source='purchase'",ct,("owner",owner));
    }

    // Expiration, cancellation and refund all withdraw the exact installation and preserve a recoverable retention period.
    private async Task Suspend(NpgsqlConnection c,NpgsqlTransaction tx,BillingOrder order,string status,DateTimeOffset at,CancellationToken ct)
    {
        var current=await Scalar(c,tx,"SELECT i.lifecycle_status FROM data.product_installations i JOIN billing.managed_installations m ON m.installation_id=i.installation_id WHERE m.order_id=@id",ct,("id",order.Id)) as string;
        if(current is not null&&current is not ("retention_61_days" or "deletion_due" or "deleting" or "deleted"))
        {
            var resume=current=="ready"&&!provisioning.Enabled?"ready":"provisioning_queued";
            await Execute(c,tx,"UPDATE billing.orders SET resume_state=@resume WHERE id=@id",ct,("resume",resume),("id",order.Id));
            await Transition(c,tx,order.Id,current,"retention_61_days","billing_"+status,ct,at);
        }
        await Execute(c,tx,"UPDATE billing.orders SET status=@status,last_event_at=GREATEST(last_event_at,@at),updated_at=now(),decision_code=@status WHERE id=@id",ct,("id",order.Id),("status",status),("at",at.UtcDateTime));
        if (provisioning.Enabled)
            await Execute(c, tx, """
                UPDATE billing.provisioning_jobs SET status='suspending',execution_attempts=0,retry_at=now(),
                    lease_hash=NULL,lease_until=NULL,failure_code='',updated_at=now()
                WHERE order_id=@id AND status NOT IN ('suspending','retained')
                """, ct, ("id", order.Id));
        else
            await Execute(c,tx,"UPDATE billing.provisioning_jobs SET status='cancelled',updated_at=now() WHERE order_id=@id AND status='queued'",ct,("id",order.Id));
        await RefreshEntitlement(c,tx,order.Owner,ct);
        await Audit(c,tx,null,"system","billing_"+status,order.Id,"Verified billing state",ct);
    }
}
