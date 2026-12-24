using Npgsql;

namespace PocketRankingsAccount.Services;

public sealed partial class BillingStore
{
    // Adds host execution to the existing queue while keeping older dry-run rows readable.
    private static void EnsureProvisioningSchema(NpgsqlConnection connection)
    {
        using var command = new NpgsqlCommand("""
            ALTER TABLE billing.provisioning_jobs
                ADD COLUMN IF NOT EXISTS execution_attempts integer NOT NULL DEFAULT 0,
                ADD COLUMN IF NOT EXISTS lease_hash text,
                ADD COLUMN IF NOT EXISTS lease_until timestamptz,
                ADD COLUMN IF NOT EXISTS retry_at timestamptz NOT NULL DEFAULT now(),
                ADD COLUMN IF NOT EXISTS failure_code text NOT NULL DEFAULT '',
                ADD COLUMN IF NOT EXISTS backup_sha256 text;
            ALTER TABLE billing.provisioning_jobs DROP CONSTRAINT IF EXISTS provisioning_jobs_status_check;
            ALTER TABLE billing.provisioning_jobs ADD CONSTRAINT provisioning_jobs_status_check
                CHECK (status IN ('queued','dry_run_complete','cancelled','attention','installing','ready','suspending','retained'));
            CREATE INDEX IF NOT EXISTS ix_billing_provision_execution
                ON billing.provisioning_jobs(retry_at,order_id)
                WHERE status IN ('queued','dry_run_complete','installing','suspending');

            CREATE TABLE IF NOT EXISTS billing.provisioning_nonces(
                nonce uuid PRIMARY KEY,
                expires_at timestamptz NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_billing_provision_nonce_expiry ON billing.provisioning_nonces(expires_at);

            CREATE OR REPLACE FUNCTION billing.advance_host_installation(
                p_id uuid, p_lease text, p_step text, p_origin text, p_key uuid, p_pem text)
            RETURNS boolean LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $$
            DECLARE item billing.orders%ROWTYPE; registry data.product_installations%ROWTYPE;
                    old_rank integer; next_rank integer; next_state text;
            BEGIN
                SELECT o.* INTO item FROM billing.orders o JOIN billing.managed_installations m ON m.order_id=o.id
                    WHERE o.id=p_id FOR UPDATE OF o;
                IF NOT FOUND OR item.status<>'active' OR item.provider<>'fixture' OR item.paid_until IS NULL
                    OR item.paid_until<=now() THEN RETURN false; END IF;
                PERFORM 1 FROM billing.provisioning_jobs j WHERE j.order_id=p_id AND j.status='installing'
                    AND j.lease_hash=p_lease AND j.lease_until>now() FOR UPDATE;
                IF NOT FOUND THEN RETURN false; END IF;
                SELECT i.* INTO registry FROM data.product_installations i JOIN billing.managed_installations m
                    ON m.installation_id=i.installation_id WHERE m.order_id=p_id AND i.owner_person_id=item.owner_person_id
                    AND i.product_type='tournament' AND i.installation_key=item.slug FOR UPDATE OF i;
                IF NOT FOUND THEN RETURN false; END IF;
                old_rank:=array_position(ARRAY['provisioning_queued','infrastructure_created','migrating','validating'],registry.lifecycle_status);
                next_rank:=array_position(ARRAY['queued','infrastructure','migration','validation','ready'],p_step);
                IF old_rank IS NULL OR next_rank IS NULL OR next_rank<2 OR next_rank>old_rank+1 THEN RETURN false; END IF;
                IF next_rank<=old_rank THEN RETURN true; END IF;
                next_state:=(ARRAY['provisioning_queued','infrastructure_created','migrating','validating','ready'])[next_rank];

                IF next_state='ready' THEN
                    IF p_origin IS NULL OR p_origin !~ '^https://[a-z0-9-]+[.][a-z0-9.-]+[.]example[.]test(:[0-9]{1,5})?$'
                        OR split_part(substr(p_origin,9),'.',1)<>item.slug
                        OR p_key IS NULL OR p_pem IS NULL OR length(p_pem) NOT BETWEEN 100 AND 4096
                        OR position('PRIVATE KEY' in p_pem)>0 THEN RETURN false; END IF;
                    INSERT INTO data.organizer_access_keys AS k(installation_id,key_id,public_key_pem,valid_from,valid_until)
                        VALUES(registry.installation_id,p_key,p_pem,now()-interval '1 minute',now()+interval '14 days')
                        ON CONFLICT(installation_id,key_id) DO UPDATE SET valid_until=EXCLUDED.valid_until
                        WHERE k.public_key_pem=EXCLUDED.public_key_pem AND k.revoked_at IS NULL;
                    IF NOT FOUND THEN RETURN false; END IF;
                    UPDATE data.product_installations SET public_origin=p_origin,
                        identity_callback_url=p_origin||'/player-access/complete',
                        organizer_callback_url=p_origin||'/organizer-access/complete',updated_at=now()
                        WHERE installation_id=registry.installation_id;
                END IF;
                UPDATE data.product_installations SET lifecycle_status=next_state,updated_at=now()
                    WHERE installation_id=registry.installation_id;
                INSERT INTO data.product_lifecycle_history(
                    lifecycle_history_id,installation_id,from_status,to_status,reason_code,occurred_at,request_id)
                    VALUES(gen_random_uuid(),registry.installation_id,registry.lifecycle_status,next_state,'host_'||p_step,now(),gen_random_uuid());
                RETURN true;
            END $$;
            REVOKE ALL ON FUNCTION billing.advance_host_installation(uuid,text,text,text,uuid,text) FROM PUBLIC;
            """, connection);
        command.ExecuteNonQuery();
    }
}
