using Dapper;
using Sunwax.Core.Tenants;
using Sunwax.Sdk;

namespace Sunwax.Core.Modules;

public sealed record TenantModuleInfo(string Id, string Name, string Version, bool Enabled, int? LicensedSeats);

public sealed class TenantModuleService(
    ModuleRegistry registry, IDbSession db, IAuditLog audit, IEventPublisher events,
    TenantContext tenant, IServiceProvider services)
{
    public async Task<IReadOnlyList<TenantModuleInfo>> ListAsync(CancellationToken ct)
    {
        var conn = await db.ConnectionAsync(ct);
        var enabled = (await conn.QueryAsync<string>(
            "select module_id from core.tenant_modules where enabled", transaction: db.Transaction)).ToHashSet();
        var seats = (await conn.QueryAsync<(string ModuleId, int Seats)>("""
            select module_id, seats from core.module_licenses
            where valid_from <= current_date and (valid_until is null or valid_until >= current_date)
            """, transaction: db.Transaction)).ToDictionary(x => x.ModuleId, x => x.Seats);

        return registry.Modules
            .Select(m => new TenantModuleInfo(m.Manifest.Id, m.Manifest.Name, m.Manifest.Version,
                enabled.Contains(m.Manifest.Id), seats.TryGetValue(m.Manifest.Id, out var s) ? s : null))
            .ToList();
    }

    public async Task<bool> IsEnabledAsync(string moduleId, CancellationToken ct)
    {
        var conn = await db.ConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<bool>(
            "select exists (select 1 from core.tenant_modules where module_id = @moduleId and enabled)",
            new { moduleId }, db.Transaction);
    }

    /// <summary>Aktiviert ein Modul samt Abhängigkeiten für den aktuellen Mandanten.</summary>
    public async Task EnableAsync(string moduleId, CancellationToken ct)
    {
        var tenantId = tenant.RequireTenant();
        var conn = await db.ConnectionAsync(ct);
        var t = await conn.QuerySingleAsync<(string LegalForm, string ProfileId, string Settings)>(
            "select legal_form, profile_id, settings::text from core.tenants where id = @tenantId",
            new { tenantId }, db.Transaction);
        var settings = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(t.Settings) ?? [];

        foreach (var module in registry.WithDependencies(moduleId))
        {
            var id = module.Manifest.Id;
            if (await IsEnabledAsync(id, ct)) continue;

            await conn.ExecuteAsync("""
                insert into core.tenant_modules (tenant_id, module_id, enabled) values (@tenantId, @id, true)
                on conflict (tenant_id, module_id) do update set enabled = true, enabled_at = now()
                """, new { tenantId, id }, db.Transaction);

            await module.OnEnableForTenantAsync(
                new ModuleActivationContext(tenantId, t.LegalForm, t.ProfileId, settings, db, services), ct);

            await audit.WriteAsync(new AuditEntry("module.enabled", "core.tenant_module", id,
                After: new { module = id, module.Manifest.Version }), ct);
            await events.PublishAsync("core.module.enabled", new { moduleId = id }, ct: ct);
        }
    }

    public async Task SetLicenseAsync(string moduleId, int seats, CancellationToken ct)
    {
        registry.Get(moduleId);
        var tenantId = tenant.RequireTenant();
        var conn = await db.ConnectionAsync(ct);
        await conn.ExecuteAsync("""
            insert into core.module_licenses (tenant_id, module_id, seats) values (@tenantId, @moduleId, @seats)
            on conflict (tenant_id, module_id, valid_from) do update set seats = excluded.seats
            """, new { tenantId, moduleId, seats }, db.Transaction);
        await audit.WriteAsync(new AuditEntry("license.set", "core.module_license", moduleId,
            After: new { moduleId, seats }), ct);
    }
}
