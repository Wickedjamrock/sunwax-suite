using System.Text.Json;
using Dapper;
using Npgsql;
using Sunwax.Core.Audit;
using Sunwax.Core.Database;
using Sunwax.Sdk;
using Sunwax.SharedKernel;

namespace Sunwax.Core.Modules;

/// <summary>
/// Kennt alle mitgelieferten Module, prüft Abhängigkeiten und liefert sie in Startreihenfolge.
/// </summary>
public sealed class ModuleRegistry
{
    public IReadOnlyList<IModule> Modules { get; }

    public ModuleRegistry(IEnumerable<IModule> modules)
    {
        var byId = new Dictionary<string, IModule>();
        foreach (var m in modules)
        {
            if (!byId.TryAdd(m.Manifest.Id, m))
                throw new InvalidOperationException($"Modul-ID '{m.Manifest.Id}' ist doppelt registriert.");
        }

        foreach (var m in byId.Values)
        foreach (var req in m.Manifest.Requires)
            if (!byId.ContainsKey(req))
                throw new InvalidOperationException($"Modul '{m.Manifest.Id}' benötigt '{req}', das nicht installiert ist.");

        Modules = TopologicalOrder(byId);
    }

    public IModule Get(string id) =>
        Modules.FirstOrDefault(m => m.Manifest.Id == id)
        ?? throw new DomainException("unknown_module", $"Modul '{id}' ist nicht installiert.");

    /// <summary>Modul inkl. aller Abhängigkeiten, Abhängigkeiten zuerst.</summary>
    public IReadOnlyList<IModule> WithDependencies(string id)
    {
        var result = new List<IModule>();
        void Visit(IModule m)
        {
            foreach (var r in m.Manifest.Requires) Visit(Get(r));
            if (!result.Contains(m)) result.Add(m);
        }
        Visit(Get(id));
        return result;
    }

    private static List<IModule> TopologicalOrder(Dictionary<string, IModule> byId)
    {
        var order = new List<IModule>();
        var state = new Dictionary<string, int>(); // 1 = in Arbeit, 2 = fertig
        void Visit(IModule m)
        {
            var id = m.Manifest.Id;
            if (state.TryGetValue(id, out var s))
            {
                if (s == 1) throw new InvalidOperationException($"Zyklische Modulabhängigkeit bei '{id}'.");
                return;
            }
            state[id] = 1;
            foreach (var r in m.Manifest.Requires) Visit(byId[r]);
            state[id] = 2;
            order.Add(m);
        }
        foreach (var m in byId.Values.OrderBy(m => m.Manifest.Id)) Visit(m);
        return order;
    }

    /// <summary>Beim Start: Migrationen ausführen und Module in core.modules eintragen.</summary>
    public async Task InstallAsync(NpgsqlDataSource dataSource, MigrationRunner migrations, CancellationToken ct = default)
    {
        await migrations.RunAsync("core", typeof(ModuleRegistry).Assembly, ct);
        foreach (var m in Modules)
        {
            await migrations.RunAsync(m.Manifest.Id, m.MigrationsAssembly, ct);
            await using var conn = await dataSource.OpenConnectionAsync(ct);
            await conn.ExecuteAsync("""
                insert into core.modules (id, name, version, manifest) values (@Id, @Name, @Version, cast(@manifest as jsonb))
                on conflict (id) do update set name = excluded.name, version = excluded.version, manifest = excluded.manifest
                """, new { m.Manifest.Id, m.Manifest.Name, m.Manifest.Version, manifest = JsonSerializer.Serialize(m.Manifest, AuditLog.Json) });
        }
    }
}
