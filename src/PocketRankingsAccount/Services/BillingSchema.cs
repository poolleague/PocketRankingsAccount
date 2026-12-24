using Npgsql;

namespace PocketRankingsAccount.Services;

public sealed partial class BillingStore
{
    // Billing is an additive migration owned exclusively by Account.
    internal static void EnsureSchema(NpgsqlConnection connection)
    {
        using var command=new NpgsqlCommand("""
            CREATE SCHEMA IF NOT EXISTS billing;
            CREATE TABLE IF NOT EXISTS billing.coupons(
                id uuid PRIMARY KEY, code_hash text NOT NULL UNIQUE, hint text NOT NULL,
                percent_off integer NOT NULL CHECK(percent_off BETWEEN 1 AND 100),
                maximum integer NOT NULL CHECK(maximum BETWEEN 1 AND 10000),
                expires_at timestamptz NOT NULL, enabled boolean NOT NULL DEFAULT true,
                created_by uuid NOT NULL REFERENCES idn.people(person_id), created_at timestamptz NOT NULL DEFAULT now()
            );
            CREATE TABLE IF NOT EXISTS billing.orders(
                id uuid PRIMARY KEY, owner_person_id uuid NOT NULL REFERENCES idn.people(person_id),
                slug text NOT NULL CHECK(slug ~ '^[a-z0-9][a-z0-9-]{1,38}[a-z0-9]$'),
                provider text NOT NULL CHECK(provider IN ('fixture','stripe_test')),
                status text NOT NULL CHECK(status IN ('pending','active','past_due','cancelled','refunded','attention','expired')),
                coupon_id uuid REFERENCES billing.coupons(id), percent_off integer NOT NULL DEFAULT 0 CHECK(percent_off BETWEEN 0 AND 100),
                created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now(),
                paid_until timestamptz, last_event_at timestamptz, subscription_hash text UNIQUE, subscription_cipher text,
                customer_cipher text, resume_state text, decision_code text NOT NULL DEFAULT '',
                CHECK((subscription_hash IS NULL)=(subscription_cipher IS NULL))
            );
            ALTER TABLE billing.orders ADD COLUMN IF NOT EXISTS checkout_hash text UNIQUE, ADD COLUMN IF NOT EXISTS checkout_cipher text;
            CREATE UNIQUE INDEX IF NOT EXISTS ux_billing_reserved_slug ON billing.orders(slug) WHERE status<>'expired';
            CREATE INDEX IF NOT EXISTS ix_billing_owner ON billing.orders(owner_person_id,created_at DESC);
            CREATE INDEX IF NOT EXISTS ix_billing_due ON billing.orders(paid_until) WHERE status='active';
            CREATE TABLE IF NOT EXISTS billing.invoices(
                id uuid PRIMARY KEY, order_id uuid NOT NULL REFERENCES billing.orders(id),
                provider_invoice_hash text NOT NULL UNIQUE, payment_cipher text,
                amount integer NOT NULL CHECK(amount BETWEEN 0 AND 599),
                refunded integer NOT NULL DEFAULT 0 CHECK(refunded BETWEEN 0 AND amount),
                paid_at timestamptz NOT NULL, period_end timestamptz NOT NULL,
                status text NOT NULL DEFAULT 'paid' CHECK(status IN ('paid','refund_requested','refunded','refund_attention'))
            );
            CREATE INDEX IF NOT EXISTS ix_billing_invoices_order ON billing.invoices(order_id,paid_at DESC);
            CREATE TABLE IF NOT EXISTS billing.events(
                event_hash text PRIMARY KEY, order_id uuid NOT NULL REFERENCES billing.orders(id),
                kind text NOT NULL, occurred_at timestamptz NOT NULL, handled_at timestamptz NOT NULL DEFAULT now()
            );
            CREATE TABLE IF NOT EXISTS billing.refunds(
                id uuid PRIMARY KEY, invoice_id uuid NOT NULL UNIQUE REFERENCES billing.invoices(id),
                requested_by uuid NOT NULL REFERENCES idn.people(person_id), amount integer NOT NULL CHECK(amount>0),
                status text NOT NULL CHECK(status IN ('pending','completed','attention')),
                created_at timestamptz NOT NULL DEFAULT now(), updated_at timestamptz NOT NULL DEFAULT now()
            );
            CREATE TABLE IF NOT EXISTS billing.provisioning_jobs(
                order_id uuid PRIMARY KEY REFERENCES billing.orders(id),
                status text NOT NULL CHECK(status IN ('queued','dry_run_complete','cancelled','attention')),
                attempts integer NOT NULL DEFAULT 0, plan jsonb, updated_at timestamptz NOT NULL DEFAULT now()
            );
            CREATE INDEX IF NOT EXISTS ix_billing_provision_queue ON billing.provisioning_jobs(updated_at) WHERE status='queued';
            -- Only the narrow migration-owned routines can link and mutate an installation created by billing.
            CREATE TABLE IF NOT EXISTS billing.managed_installations(
                order_id uuid PRIMARY KEY REFERENCES billing.orders(id),
                installation_id uuid NOT NULL UNIQUE REFERENCES data.product_installations(installation_id)
            );
            CREATE OR REPLACE FUNCTION billing.create_installation(p_id uuid) RETURNS boolean
            LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
            DECLARE item billing.orders%ROWTYPE;
            BEGIN
              SELECT * INTO item FROM billing.orders WHERE id=p_id FOR UPDATE;
              IF NOT FOUND OR item.status<>'active' OR item.paid_until<=now() THEN RETURN false; END IF;
              INSERT INTO data.product_installations(installation_id,owner_person_id,product_type,installation_key,lifecycle_status)
              VALUES(item.id,item.owner_person_id,'tournament',item.slug,'purchase_confirmed') ON CONFLICT DO NOTHING;
              IF NOT FOUND THEN RETURN false; END IF;
              INSERT INTO billing.managed_installations(order_id,installation_id) VALUES(item.id,item.id);
              INSERT INTO data.product_lifecycle_history(lifecycle_history_id,installation_id,from_status,to_status,reason_code,occurred_at,request_id)
              VALUES(gen_random_uuid(),item.id,NULL,'purchase_confirmed','payment_confirmed',now(),gen_random_uuid());
              RETURN true;
            END $$;
            CREATE OR REPLACE FUNCTION billing.transition_installation(p_id uuid,p_from text,p_to text,p_reason text,p_at timestamptz)
                RETURNS boolean LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
            DECLARE item billing.orders%ROWTYPE; registry data.product_installations%ROWTYPE; allowed boolean:=false;
            BEGIN
              SELECT o.* INTO item FROM billing.orders o JOIN billing.managed_installations m ON m.order_id=o.id WHERE o.id=p_id FOR UPDATE OF o;
              IF NOT FOUND THEN RETURN false; END IF;
              SELECT i.* INTO registry FROM data.product_installations i JOIN billing.managed_installations m ON m.installation_id=i.installation_id
              WHERE m.order_id=p_id AND i.owner_person_id=item.owner_person_id AND i.product_type='tournament' AND i.installation_key=item.slug FOR UPDATE OF i;
              IF NOT FOUND OR registry.lifecycle_status<>p_from THEN RETURN false; END IF;
              IF item.status='active' AND item.paid_until>now() AND
                 ((p_from='purchase_confirmed' AND p_to='entitlement_recorded' AND p_reason='entitlement_recorded') OR
                  (p_from='entitlement_recorded' AND p_to='provisioning_queued' AND p_reason IN ('queued_dry_run','queued_host')))
              THEN allowed:=true;
              ELSIF p_to='retention_61_days' AND p_from NOT IN ('retention_61_days','deletion_due','deleting','deleted') AND
                  p_reason IN ('billing_past_due','billing_cancelled','billing_refunded','billing_attention') AND p_at IS NOT NULL AND p_at<=now()+interval '5 minutes'
              THEN allowed:=true;
              ELSIF p_from='retention_61_days' AND p_to IN ('ready','provisioning_queued') AND p_reason='payment_recovered' AND p_to=item.resume_state
                  AND item.status='active' AND item.paid_until>now() AND registry.deletion_due_at>now() AND NOT registry.legal_hold_active
              THEN allowed:=true;
              ELSIF p_from='retention_61_days' AND p_to='deletion_due' AND p_reason='retention_elapsed'
                  AND registry.deletion_due_at<=now() AND NOT registry.legal_hold_active AND item.status<>'active'
              THEN allowed:=true;
              END IF;
              IF NOT allowed THEN RETURN false; END IF;
              UPDATE data.product_installations SET lifecycle_status=p_to,
                  access_disabled_at=CASE WHEN p_to='retention_61_days' THEN p_at WHEN p_reason='payment_recovered' THEN NULL ELSE access_disabled_at END,
                  deletion_due_at=CASE WHEN p_to='retention_61_days' THEN p_at+interval '61 days' WHEN p_reason='payment_recovered' THEN NULL ELSE deletion_due_at END,
                  updated_at=now() WHERE installation_id=registry.installation_id;
              INSERT INTO data.product_lifecycle_history(lifecycle_history_id,installation_id,from_status,to_status,reason_code,occurred_at,request_id)
              VALUES(gen_random_uuid(),registry.installation_id,p_from,p_to,p_reason,now(),gen_random_uuid());
              RETURN true;
            END $$;
            REVOKE ALL ON FUNCTION billing.create_installation(uuid),billing.transition_installation(uuid,text,text,text,timestamptz) FROM PUBLIC;
            """,connection);
        command.ExecuteNonQuery();
        EnsureProvisioningSchema(connection);
    }
}
