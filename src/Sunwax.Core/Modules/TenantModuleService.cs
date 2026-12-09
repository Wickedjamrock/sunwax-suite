using Dapper;
using Sunwax.Core.Tenants;
using Sunwax.Sdk;
using Sunwax.SharedKernel;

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
        var seats = (await conn.QueryAsync<(string ModuleId, int Seats)>(
            "select module_id, seats from core.module_licenses", transaction: db.Transaction))
            .ToDictionary(x => x.ModuleId, x => x.Seats);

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
        // Sperrt den Mandanten bis zum Ende der Transaktion: parallele Aktivierungen laufen nacheinander
        var t = await conn.QuerySingleOrDefaultAsync<(string LegalForm, string ProfileId, string Settings)?>(
            "select legal_form, profile_id, settings::text from core.tenants where id = @tenantId for update",
            new { tenantId }, db.Transaction)
            ?? throw new NotFoundException("Mandant nicht gefunden.");
        var settings = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(t.Settings) ?? [];
        var modules = registry.WithDependencies(moduleId);

        foreach (var module in modules)
        {
            var id = module.Manifest.Id;
            // Nur wer die Aktivierung tatsächlich vornimmt, führt den Hook aus
            var activated = await conn.ExecuteScalarAsync<string?>("""
                insert into core.tenant_modules (tenant_id, module_id, enabled) values (@tenantId, @id, true)
                on conflict (tenant_id, module_id) do update set enabled = true, enabled_at = now()
                  where core.tenant_modules.enabled = false
                returning module_id
                """, new { tenantId, id }, db.Transaction);
            if (activated is null) continue;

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
        if (!await conn.ExecuteScalarAsync<bool>("select exists (select 1 from core.tenants where id = @tenantId)",
                new { tenantId }, db.Transaction))
            throw new NotFoundException("Mandant nicht gefunden.");

        var previous = await conn.ExecuteScalarAsync<int?>("""
            select seats from core.module_licenses where module_id = @moduleId for update
            """, new { moduleId }, db.Transaction);
        await conn.ExecuteAsync("""
            insert into core.module_licenses (tenant_id, module_id, seats) values (@tenantId, @moduleId, @seats)
            on conflict (tenant_id, module_id) do update set seats = excluded.seats, updated_at = now()
            """, new { tenantId, moduleId, seats }, db.Transaction);
        await audit.WriteAsync(new AuditEntry("license.set", "core.module_license", moduleId,
            Before: previous is null ? null : new { moduleId, seats = previous }, After: new { moduleId, seats }), ct);
    }
}
