using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Sunwax.Sdk;
using Sunwax.SharedKernel;

namespace Sunwax.Core.Tests;

/// <summary>Testmodul: schreibt und schlägt danach fehl, um das Transaktionsverhalten zu prüfen.</summary>
public sealed class ProbeModule : IModule
{
    public ModuleManifest Manifest { get; } = new() { Id = "probe", Name = "Testmodul", Version = "0.0.1" };

    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        routes.MapPost("/write-then-throw", async (IAuditLog audit, CancellationToken ct) =>
        {
            await audit.WriteAsync(new AuditEntry("probe.written", "probe", "1"), ct);
            throw new DomainException("probe_failed", "Absichtlicher Fehler");
        });
        routes.MapPost("/write-then-400", async (IAuditLog audit, CancellationToken ct) =>
        {
            await audit.WriteAsync(new AuditEntry("probe.written", "probe", "2"), ct);
            return Results.BadRequest();
        });
        routes.MapPost("/write-ok", async (IAuditLog audit, CancellationToken ct) =>
        {
            await audit.WriteAsync(new AuditEntry("probe.written", "probe", "3"), ct);
            return Results.Ok();
        });
    }
}
