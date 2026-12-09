using System.Reflection;
using Dapper;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Sunwax.Core.Database;

/// <summary>
/// Führt eingebettete SQL-Skripte (Migrations/*.sql) pro Modul der Reihe nach aus.
/// Bereits ausgeführte Skripte werden in core.schema_migrations vermerkt.
/// </summary>
public sealed class MigrationRunner(NpgsqlDataSource dataSource, ILogger<MigrationRunner> logger)
{
    public async Task RunAsync(string moduleId, Assembly assembly, CancellationToken ct = default)
    {
        var scripts = assembly.GetManifestResourceNames()
            .Where(n => n.Contains(".Migrations.", StringComparison.Ordinal) && n.EndsWith(".sql", StringComparison.Ordinal))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        // Verhindert parallele Migrationen mehrerer Instanzen
        await conn.ExecuteAsync("select pg_advisory_xact_lock(4711)", transaction: tx);
        await conn.ExecuteAsync("""
            create schema if not exists core;
            create table if not exists core.schema_migrations (
              module_id text not null, script text not null, applied_at timestamptz not null default now(),
              primary key (module_id, script));
            """, transaction: tx);

        var applied = (await conn.QueryAsync<string>(
            "select script from core.schema_migrations where module_id = @moduleId", new { moduleId }, tx)).ToHashSet();

        foreach (var resource in scripts)
        {
            var name = resource[(resource.IndexOf(".Migrations.", StringComparison.Ordinal) + 12)..];
            if (applied.Contains(name)) continue;

            await using var stream = assembly.GetManifestResourceStream(resource)!;
            using var reader = new StreamReader(stream);
            var sql = await reader.ReadToEndAsync(ct);

            logger.LogInformation("Migration {Module}/{Script}", moduleId, name);
            await conn.ExecuteAsync(sql, transaction: tx);
            await conn.ExecuteAsync("insert into core.schema_migrations (module_id, script) values (@moduleId, @name)",
                new { moduleId, name }, tx);
        }

        await tx.CommitAsync(ct);
    }
}
