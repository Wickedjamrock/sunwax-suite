using System.Reflection;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Sunwax.Sdk;

/// <summary>
/// Vertrag zwischen Core und Modul. Ein Modul referenziert nur Sunwax.Sdk, nie Sunwax.Core.
/// </summary>
public interface IModule
{
    ModuleManifest Manifest { get; }

    /// <summary>Assembly mit eingebetteten SQL-Migrationen (Migrations/*.sql).</summary>
    Assembly MigrationsAssembly => GetType().Assembly;

    void ConfigureServices(IServiceCollection services) { }

    /// <summary>Endpunkte unter /api/v1/{modul-id}. Der Core prüft, ob das Modul für den Mandanten aktiv ist.</summary>
    void MapEndpoints(IEndpointRouteBuilder routes) { }

    /// <summary>Wird aufgerufen, wenn das Modul für einen Mandanten aktiviert wird (z. B. Kontenplan laden).</summary>
    Task OnEnableForTenantAsync(ModuleActivationContext context, CancellationToken ct) => Task.CompletedTask;
}

public sealed record ModuleActivationContext(
    Guid TenantId,
    string LegalForm,
    string ProfileId,
    IReadOnlyDictionary<string, string> Settings,
    IDbSession Db,
    IServiceProvider Services);
