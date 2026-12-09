using System.Text.Json;
using Dapper;
using Sunwax.Core.Tenants;
using Sunwax.Sdk;

namespace Sunwax.Core.Audit;

public sealed class AuditLog(IDbSession db, TenantContext tenant) : IAuditLog
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task WriteAsync(AuditEntry entry, CancellationToken ct = default)
    {
        var tenantId = tenant.RequireTenant();
        var conn = await db.ConnectionAsync(ct);

        // Serialisiert Einträge pro Mandant, damit die Kette lückenlos bleibt
        await conn.ExecuteAsync(new CommandDefinition("select pg_advisory_xact_lock(hashtextextended(@k, 0))",
            new { k = "audit:" + tenantId }, db.Transaction, cancellationToken: ct));

        await conn.ExecuteAsync(new CommandDefinition("""
            with prev as (
              select seq, hash from core.audit_log where tenant_id = @tenantId order by seq desc limit 1
            ), v as (
              select coalesce((select seq from prev), 0) + 1 as seq,
                     coalesce((select hash from prev), repeat('0', 64)) as prev_hash,
                     date_trunc('microseconds', clock_timestamp()) as ts,
                     cast(@before as jsonb) as b, cast(@after as jsonb) as a
            )
            , ins as (
              insert into core.audit_log
                (tenant_id, seq, occurred_at, actor, action, entity, entity_id, before, after, reason, request_id, prev_hash, hash)
              select @tenantId, v.seq, v.ts, @actor, @action, @entity, @entityId, v.b, v.a, @reason, @requestId, v.prev_hash,
                     core.audit_hash(@tenantId, v.seq, v.ts, @actor, @action, @entity, @entityId, v.b, v.a, @reason, @requestId, v.prev_hash)
              from v
              returning seq, hash
            )
            insert into core.audit_heads (tenant_id, seq, hash)
            select @tenantId, seq, hash from ins
            on conflict (tenant_id) do update set seq = excluded.seq, hash = excluded.hash
            """,
            new
            {
                tenantId,
                actor = tenant.Actor,
                action = entry.Action,
                entity = entry.Entity,
                entityId = entry.EntityId,
                before = entry.Before is null ? null : JsonSerializer.Serialize(entry.Before, Json),
                after = entry.After is null ? null : JsonSerializer.Serialize(entry.After, Json),
                reason = entry.Reason,
                requestId = tenant.RequestId,
            }, db.Transaction, cancellationToken: ct));
    }
}

public sealed record AuditRecord(long Seq, DateTime OccurredAt, string Actor, string Action, string Entity,
    string EntityId, string? Before, string? After, string? Reason, string Hash);

public sealed record AuditVerification(bool Valid, long Entries, long? FirstBrokenSeq);

public sealed class AuditQueries(IDbSession db)
{
    public async Task<IReadOnlyList<AuditRecord>> ListAsync(int limit, CancellationToken ct)
    {
        var conn = await db.ConnectionAsync(ct);
        var rows = await conn.QueryAsync<AuditRecord>(new CommandDefinition("""
            select seq, occurred_at as OccurredAt, actor, action, entity, entity_id as EntityId,
                   before::text as Before, after::text as After, reason, hash
            from core.audit_log order by seq desc limit @limit
            """, new { limit = Math.Clamp(limit, 1, 500) }, db.Transaction, cancellationToken: ct));
        return rows.ToList();
    }

    /// <summary>
    /// Prüft die Hash-Kette des aktuellen Mandanten vollständig und vergleicht das Ende
    /// mit dem gespeicherten Kettenkopf (erkennt auch fehlende Einträge am Ende).
    /// </summary>
    public async Task<AuditVerification> VerifyAsync(CancellationToken ct)
    {
        var conn = await db.ConnectionAsync(ct);
        var result = await conn.QuerySingleAsync<(long Entries, long? FirstBroken)>(new CommandDefinition("""
            with chain as (
              select seq, hash, prev_hash,
                     lag(hash) over (order by seq) as expected_prev,
                     row_number() over (order by seq) as rn,
                     core.audit_hash(tenant_id, seq, occurred_at, actor, action, entity, entity_id, before, after, reason, request_id, prev_hash) as recomputed
              from core.audit_log
            ), head as (
              select seq, hash from core.audit_heads
            ), last as (
              select seq, hash from chain order by seq desc limit 1
            )
            select (select count(*) from chain) as Entries,
                   coalesce(
                     (select min(seq) from chain
                       where hash <> recomputed
                          or prev_hash <> coalesce(expected_prev, repeat('0', 64))
                          or seq <> rn),
                     -- Kettenende passt nicht zum Kopf: Einträge fehlen oder wurden ersetzt
                     case when coalesce((select seq from head), 0) <> coalesce((select seq from last), 0)
                            or coalesce((select hash from head), '') <> coalesce((select hash from last), '')
                          then coalesce((select seq from last), 0) + 1
                     end) as FirstBroken
            """, transaction: db.Transaction, cancellationToken: ct));
        return new AuditVerification(result.FirstBroken is null, result.Entries, result.FirstBroken);
    }
}
