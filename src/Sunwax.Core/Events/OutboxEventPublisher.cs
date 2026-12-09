using System.Text.Json;
using Dapper;
using Sunwax.Core.Audit;
using Sunwax.Core.Tenants;
using Sunwax.Sdk;

namespace Sunwax.Core.Events;

/// <summary>
/// Transactional Outbox: das Event wird in derselben Transaktion gespeichert wie die fachlichen Daten.
/// Ein Worker verteilt es danach an die Abonnenten (folgt mit dem Worker-Prozess).
/// </summary>
public sealed class OutboxEventPublisher(IDbSession db, TenantContext tenant) : IEventPublisher
{
    public async Task PublishAsync(string type, object data, int version = 1, CancellationToken ct = default)
    {
        var conn = await db.ConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            insert into core.outbox (id, tenant_id, type, version, payload, actor, occurred_at)
            values (@id, @tenantId, @type, @version, cast(@payload as jsonb), @actor, now())
            """,
            new
            {
                id = Guid.CreateVersion7(),
                tenantId = tenant.RequireTenant(),
                type,
                version,
                payload = JsonSerializer.Serialize(data, AuditLog.Json),
                actor = tenant.Actor,
            }, db.Transaction, cancellationToken: ct));
    }
}
