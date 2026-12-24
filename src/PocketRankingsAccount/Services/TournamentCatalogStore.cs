using Npgsql;
using PocketRankingsAccount.Models;

namespace PocketRankingsAccount.Services;

// Lists only explicitly opted-in ready installations, using live owner entitlement and the canonical public route.
public sealed class TournamentCatalogStore(IConfiguration configuration,TournamentCatalogOptions options)
{
    private readonly string connectionString=configuration.GetConnectionString("PostgresDatabase")!;
    private const string EligibleOwner = """
        p.is_active AND EXISTS(SELECT 1 FROM secu.person_email_contacts email
            WHERE email.person_record_id=p.id AND email.is_primary AND email.verified_at IS NOT NULL)
        AND (EXISTS(SELECT 1 FROM idn.entitlements ent WHERE ent.person_id=p.person_id AND ent.product_type='tournament'
            AND ent.granted_at<=CURRENT_TIMESTAMP AND (ent.expires_at IS NULL OR ent.expires_at>CURRENT_TIMESTAMP))
          OR EXISTS(SELECT 1 FROM billing.managed_installations bm JOIN billing.orders b ON b.id=bm.order_id
            WHERE bm.installation_id=i.installation_id AND b.owner_person_id=p.person_id AND b.status='active' AND b.paid_until>CURRENT_TIMESTAMP))
        AND NOT EXISTS (SELECT 1 FROM billing.managed_installations bm JOIN billing.orders b ON b.id=bm.order_id WHERE bm.installation_id=i.installation_id AND (b.status<>'active' OR b.paid_until IS NULL OR b.paid_until<=CURRENT_TIMESTAMP))
        """;

    // Additive, default-private fields preserve existing installation and operational state.
    internal static void EnsureSchema(NpgsqlConnection connection)
    {
        using var command=new NpgsqlCommand("""
            ALTER TABLE data.product_installations
                ADD COLUMN IF NOT EXISTS catalog_listed boolean NOT NULL DEFAULT false,
                ADD COLUMN IF NOT EXISTS catalog_display_name text NOT NULL DEFAULT '' CHECK(length(catalog_display_name)<=100);
            CREATE INDEX IF NOT EXISTS ix_tournament_public_catalog ON data.product_installations(installation_key COLLATE "C")
                WHERE product_type='tournament' AND catalog_listed AND lifecycle_status='ready' AND access_disabled_at IS NULL;
            CREATE INDEX IF NOT EXISTS ix_tournament_owner_catalog ON data.product_installations(owner_person_id,installation_key COLLATE "C")
                WHERE product_type='tournament';
            """,connection);
        command.ExecuteNonQuery();
    }

    // Keyset pagination prevents an unbounded response or a scan determined by a user-controlled offset.
    public async Task<TournamentCatalogPage> GetPublicAsync(string search,string after,CancellationToken cancellationToken)
    {
        if(!options.Enabled)return new([],null);
        await using var connection=new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command=new NpgsqlCommand($"""
            SELECT i.installation_key,i.catalog_display_name,i.public_origin
            FROM data.product_installations i JOIN idn.people p ON p.person_id=i.owner_person_id
            WHERE i.product_type='tournament' AND i.catalog_listed AND i.lifecycle_status='ready' AND i.access_disabled_at IS NULL
              AND ({EligibleOwner})
              AND length(i.installation_key) BETWEEN 3 AND 40 AND i.installation_key ~ '^[a-z0-9][a-z0-9-]*[a-z0-9]$'
              AND i.public_origin IN ('https://'||i.installation_key||'.'||@domain||@port,'https://'||i.installation_key||'.'||@domain||@port||'/')
              AND length(btrim(i.catalog_display_name)) BETWEEN 2 AND 100
              AND i.catalog_display_name !~ '[[:cntrl:]<>]'
              AND i.installation_key COLLATE "C">@after
              AND (@search='' OR strpos(lower(i.catalog_display_name),lower(@search))>0 OR strpos(i.installation_key,lower(@search))>0)
            ORDER BY i.installation_key COLLATE "C" LIMIT @take
            """,connection){CommandTimeout=3};
        command.Parameters.AddWithValue("domain",options.Domain);
        command.Parameters.AddWithValue("port",options.PortSuffix);
        command.Parameters.AddWithValue("search",search);
        command.Parameters.AddWithValue("after",after);
        command.Parameters.AddWithValue("take",TournamentCatalogOptions.PageSize+1);
        await using var reader=await command.ExecuteReaderAsync(cancellationToken);
        var entries=new List<TournamentCatalogEntry>();
        string? next=null;
        string? lastScanned=null;
        var scanned=0;
        while(await reader.ReadAsync(cancellationToken))
        {
            if(scanned==TournamentCatalogOptions.PageSize){next=lastScanned;break;}
            var slug=reader.GetString(0);
            lastScanned=slug;
            scanned++;
            if(TournamentCatalogOptions.ValidName(reader.GetString(1)) && options.TryOrigin(slug,reader.GetString(2),out var origin))
                entries.Add(new(slug,reader.GetString(1).Trim(),origin));
        }
        return new(entries,next);
    }

    // The owner sees only their own installations; no browser-supplied Account identity determines scope.
    public async Task<TournamentOwnerListingPage> GetOwnerAsync(Guid personId,string after,CancellationToken cancellationToken)
    {
        if(!options.Enabled)return new([],null,false);
        await using var connection=new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command=new NpgsqlCommand($"""
            SELECT i.installation_key,i.catalog_display_name,i.catalog_listed,i.public_origin,
                (i.lifecycle_status='ready' AND i.access_disabled_at IS NULL AND ({EligibleOwner})) AS eligible
            FROM data.product_installations i JOIN idn.people p ON p.person_id=i.owner_person_id
            WHERE i.product_type='tournament' AND i.owner_person_id=@owner AND i.installation_key COLLATE "C">@after
              AND length(i.installation_key) BETWEEN 3 AND 40 AND i.installation_key ~ '^[a-z0-9][a-z0-9-]*[a-z0-9]$'
            ORDER BY i.installation_key COLLATE "C" LIMIT @take
            """,connection){CommandTimeout=3};
        command.Parameters.AddWithValue("owner",personId);
        command.Parameters.AddWithValue("after",after);
        command.Parameters.AddWithValue("take",TournamentCatalogOptions.PageSize+1);
        await using var reader=await command.ExecuteReaderAsync(cancellationToken);
        var entries=new List<TournamentOwnerListing>();
        string? next=null;
        while(await reader.ReadAsync(cancellationToken))
        {
            if(entries.Count==TournamentCatalogOptions.PageSize){next=entries[^1].Slug;break;}
            var slug=reader.GetString(0);
            entries.Add(new(slug,reader.GetString(1),reader.GetBoolean(2),
                reader.GetBoolean(4) && options.TryOrigin(slug,reader.GetString(3),out _)));
        }
        return new(entries,next,true);
    }

    // Recheck exact owner, verified contact, ready state and entitlement when publishing; unlisting remains safe after cancellation.
    public async Task<bool> UpdateAsync(Guid owner,TournamentListingInput input,CancellationToken cancellationToken)
    {
        if(!options.Enabled || !TournamentCatalogOptions.ValidSlug(input.InstallationKey) ||
            (input.Listed && !TournamentCatalogOptions.ValidName(input.DisplayName)))return false;
        await using var connection=new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction=await connection.BeginTransactionAsync(cancellationToken);
        Guid id;bool oldListed;string oldName;string origin;bool eligible;
        await using(var find=new NpgsqlCommand($"""
            SELECT i.installation_id,i.catalog_listed,i.catalog_display_name,i.public_origin,
                (i.lifecycle_status='ready' AND i.access_disabled_at IS NULL AND ({EligibleOwner})) AS eligible
            FROM data.product_installations i JOIN idn.people p ON p.person_id=i.owner_person_id
            WHERE i.product_type='tournament' AND i.owner_person_id=@owner AND i.installation_key=@slug FOR UPDATE OF i
            """,connection,transaction))
        {
            find.Parameters.AddWithValue("owner",owner);find.Parameters.AddWithValue("slug",input.InstallationKey);
            await using var reader=await find.ExecuteReaderAsync(cancellationToken);
            if(!await reader.ReadAsync(cancellationToken))return false;
            id=reader.GetGuid(0);oldListed=reader.GetBoolean(1);oldName=reader.GetString(2);origin=reader.GetString(3);eligible=reader.GetBoolean(4);
        }
        if(input.Listed && (!eligible || !options.TryOrigin(input.InstallationKey,origin,out _)))return false;
        var name=TournamentCatalogOptions.ValidName(input.DisplayName)?input.DisplayName.Trim():oldName;
        if(oldListed==input.Listed && oldName==name){await transaction.CommitAsync(cancellationToken);return true;}
        await using(var update=new NpgsqlCommand($"""
            UPDATE data.product_installations i SET catalog_listed=@listed,catalog_display_name=@name,updated_at=CURRENT_TIMESTAMP
            FROM idn.people p WHERE i.installation_id=@id AND i.owner_person_id=@owner AND p.person_id=i.owner_person_id
              AND (NOT @listed OR (i.lifecycle_status='ready' AND i.access_disabled_at IS NULL AND ({EligibleOwner})))
            """,connection,transaction))
        {
            update.Parameters.AddWithValue("id",id);update.Parameters.AddWithValue("owner",owner);
            update.Parameters.AddWithValue("listed",input.Listed);update.Parameters.AddWithValue("name",name);
            if(await update.ExecuteNonQueryAsync(cancellationToken)!=1)return false;
        }
        await using(var audit=new NpgsqlCommand("""
            INSERT INTO data.audit_log(actor_person_id,actor_role,area,action,detail,target_type,target_id,before_json,after_json,reason,request_id,source)
            VALUES(@owner,'person','catalog','tournament_catalog_updated','Owner updated catalog listing','tournament_installation',@id,
                jsonb_build_object('listed',@before),jsonb_build_object('listed',@after),'Owner changed public listing',@request,'TournamentCatalog')
            """,connection,transaction))
        {
            audit.Parameters.AddWithValue("owner",owner);audit.Parameters.AddWithValue("id",id.ToString("D"));
            audit.Parameters.AddWithValue("before",oldListed);audit.Parameters.AddWithValue("after",input.Listed);
            audit.Parameters.AddWithValue("request",Guid.NewGuid().ToString("D"));
            await audit.ExecuteNonQueryAsync(cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
