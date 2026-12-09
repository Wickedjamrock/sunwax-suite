using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Sunwax.Core.Audit;
using Sunwax.Core.Database;
using Sunwax.Core.Events;
using Sunwax.Core.Modules;
using Sunwax.Core.Profiles;
using Sunwax.Core.Tenants;
using Sunwax.Sdk;
using Sunwax.SharedKernel;

namespace Sunwax.Core.Api;

public static class CoreHosting
{
    public const string TenantHeader = "X-Tenant-Id";
    public const string ActorHeader = "X-Actor";

    /// <summary>
    /// Registriert Core-Dienste und die übergebenen Module. Weitere Module können als
    /// IModule-Singleton im DI-Container registriert werden und werden ebenfalls geladen.
    /// </summary>
    public static IServiceCollection AddSunwaxCore(this IServiceCollection services, string connectionString,
        string profilesDirectory, params IModule[] modules)
    {
        services.AddSingleton(_ => new NpgsqlDataSourceBuilder(connectionString).Build());
        services.AddSingleton<MigrationRunner>();
        foreach (var m in modules) services.AddSingleton(m);
        services.AddSingleton(sp => new ModuleRegistry(sp.GetServices<IModule>()));
        services.AddSingleton(new ProfileCatalog(profilesDirectory));

        services.AddScoped<TenantContext>();
        services.AddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
        services.AddScoped<DbSession>();
        services.AddScoped<IDbSession>(sp => sp.GetRequiredService<DbSession>());
        services.AddScoped<IAuditLog, AuditLog>();
        services.AddScoped<AuditQueries>();
        services.AddScoped<IEventPublisher, OutboxEventPublisher>();
        services.AddScoped<TenantModuleService>();
        services.AddScoped<TenantService>();

        foreach (var m in modules) m.ConfigureServices(services);
        return services;
    }

    /// <summary>Migrationen ausführen und Module registrieren.</summary>
    public static async Task InitializeSunwaxAsync(this IServiceProvider sp, CancellationToken ct = default)
    {
        var dataSource = sp.GetRequiredService<NpgsqlDataSource>();
        await EnsureRowLevelSecurityAppliesAsync(dataSource, ct);
        var registry = sp.GetRequiredService<ModuleRegistry>();
        await registry.InstallAsync(dataSource, sp.GetRequiredService<MigrationRunner>(), ct);
    }

    /// <summary>
    /// Superuser und Rollen mit BYPASSRLS umgehen Row-Level-Security. Dann wäre die
    /// Mandantentrennung wirkungslos, darum verweigert die Anwendung den Start.
    /// </summary>
    private static async Task EnsureRowLevelSecurityAppliesAsync(NpgsqlDataSource dataSource, CancellationToken ct)
    {
        await using var conn = await dataSource.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(
            "select rolsuper or rolbypassrls from pg_roles where rolname = current_user", conn);
        if ((bool)(await cmd.ExecuteScalarAsync(ct))!)
            throw new InvalidOperationException(
                "Der Datenbankbenutzer ist Superuser oder hat BYPASSRLS. Die Mandantentrennung würde nicht greifen. " +
                "Bitte einen eigenen Benutzer ohne diese Rechte verwenden (siehe infra/postgres/init.sh).");
    }

    /// <summary>
    /// Middleware: Mandant und Akteur aus der Anfrage lesen, Fachfehler als Problem Details ausgeben.
    /// <paramref name="allowHeaderIdentity"/> ist eine Übergangslösung bis zur Anmeldung und darf nur in
    /// der Entwicklung aktiv sein (Program.cs verweigert sonst den Start).
    /// </summary>
    public static IApplicationBuilder UseSunwaxCore(this IApplicationBuilder app, bool allowHeaderIdentity) => app.Use(async (ctx, next) =>
    {
        var tc = ctx.RequestServices.GetRequiredService<TenantContext>();
        tc.RequestId = ctx.TraceIdentifier;
        if (!allowHeaderIdentity && ctx.Request.Path.StartsWithSegments("/api"))
        {
            await Results.Problem(statusCode: 401, title: "Anmeldung erforderlich").ExecuteAsync(ctx);
            return;
        }
        if (ctx.Request.Headers.TryGetValue(TenantHeader, out var t))
        {
            if (!Guid.TryParse(t, out var id))
            {
                await Results.Problem(statusCode: 400, title: "Ungültige Mandanten-ID").ExecuteAsync(ctx);
                return;
            }
            tc.TenantId = id;
        }
        tc.Actor = ctx.Request.Headers.TryGetValue(ActorHeader, out var a) && !string.IsNullOrWhiteSpace(a)
            ? $"user:{a}" : "anonymous";

        try
        {
            await next(ctx);
        }
        catch (DomainException ex) when (!ctx.Response.HasStarted)
        {
            var status = ex is NotFoundException ? 404 : 400;
            await Results.Problem(statusCode: status, title: ex.Message,
                extensions: new Dictionary<string, object?> { ["code"] = ex.Code }).ExecuteAsync(ctx);
        }
    });

    /// <summary>
    /// Alle API-Endpunkte unter /api/v1. Transaktion wird nach erfolgreichem Handler und
    /// vor dem Schreiben der Antwort bestätigt.
    /// </summary>
    public static RouteGroupBuilder MapSunwaxApi(this IEndpointRouteBuilder routes)
    {
        var api = routes.MapGroup("/api/v1").AddEndpointFilter(async (ctx, next) =>
        {
            var db = ctx.HttpContext.RequestServices.GetRequiredService<DbSession>();
            try
            {
                var result = await next(ctx);
                // Fehlerantworten (4xx/5xx) dürfen keine Änderungen speichern
                var failed = result is IStatusCodeHttpResult { StatusCode: >= 400 };
                if (db.IsOpen)
                {
                    if (failed) await db.RollbackAsync();
                    else await db.CommitAsync();
                }
                return result;
            }
            catch
            {
                if (db.IsOpen) await db.RollbackAsync();
                throw;
            }
        });

        MapCore(api.MapGroup("/core").WithTags("Core"));

        var registry = routes.ServiceProvider.GetRequiredService<ModuleRegistry>();
        foreach (var module in registry.Modules)
        {
            var id = module.Manifest.Id;
            var group = api.MapGroup("/" + id).WithTags(module.Manifest.Name).AddEndpointFilter(async (ctx, next) =>
            {
                var svc = ctx.HttpContext.RequestServices.GetRequiredService<TenantModuleService>();
                ctx.HttpContext.RequestServices.GetRequiredService<TenantContext>().RequireTenant();
                if (!await svc.IsEnabledAsync(id, ctx.HttpContext.RequestAborted))
                    return Results.Problem(statusCode: 403, title: $"Modul '{id}' ist für diesen Mandanten nicht aktiv.");
                return await next(ctx);
            });
            module.MapEndpoints(group);
        }
        return api;
    }

    private static void MapCore(RouteGroupBuilder core)
    {
        core.MapGet("/legal-forms", (TenantService s, CancellationToken ct) => s.LegalFormsAsync(ct));
        core.MapGet("/profiles", (ProfileCatalog p) => p.All);

        core.MapPost("/tenants", async (CreateTenantRequest req, TenantService s, CancellationToken ct) =>
        {
            var t = await s.CreateAsync(req, ct);
            return Results.Created($"/api/v1/core/tenant", t);
        });
        core.MapGet("/tenant", (TenantService s, CancellationToken ct) => s.GetAsync(ct));
        core.MapPut("/tenant/legal-form", (ChangeLegalFormRequest req, TenantService s, CancellationToken ct) =>
            s.ChangeLegalFormAsync(req, ct));

        core.MapGet("/modules", (TenantModuleService s, TenantContext t, CancellationToken ct) =>
        {
            t.RequireTenant();
            return s.ListAsync(ct);
        });
        core.MapPost("/modules/{moduleId}/enable", async (string moduleId, TenantModuleService s, CancellationToken ct) =>
        {
            await s.EnableAsync(moduleId, ct);
            return Results.NoContent();
        });
        core.MapPut("/modules/{moduleId}/license", async (string moduleId, LicenseRequest req, TenantModuleService s, CancellationToken ct) =>
        {
            if (req.Seats < 0) throw new DomainException("invalid_seats", "Anzahl Lizenzen darf nicht negativ sein.");
            await s.SetLicenseAsync(moduleId, req.Seats, ct);
            return Results.NoContent();
        });

        core.MapGet("/audit", (AuditQueries q, TenantContext t, int? limit, CancellationToken ct) =>
        {
            t.RequireTenant();
            return q.ListAsync(limit ?? 100, ct);
        });
        core.MapGet("/audit/verify", (AuditQueries q, TenantContext t, CancellationToken ct) =>
        {
            t.RequireTenant();
            return q.VerifyAsync(ct);
        });
    }
}

public sealed record LicenseRequest(int Seats);
