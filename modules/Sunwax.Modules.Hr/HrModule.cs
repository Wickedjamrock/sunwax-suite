using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Sunwax.Sdk;

namespace Sunwax.Modules.Hr;

public sealed class HrModule : IModule
{
    public ModuleManifest Manifest { get; } = new()
    {
        Id = "hr",
        Name = "Personal",
        Version = "0.1.0",
        // Personal bucht später Lohnaufwand über Events in Finanzen, darum Abhängigkeit
        Requires = ["finance"],
        Permissions =
        [
            new("hr.employee.read", "Mitarbeitende ansehen"),
            new("hr.employee.manage", "Mitarbeitende bearbeiten"),
            new("hr.employee.read_salary", "Lohndaten ansehen"),
            new("hr.absence.manage", "Abwesenheiten verwalten"),
        ],
        Menu = [new("Personal", "/hr", "users")],
    };

    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/status", () => Results.Ok(new { module = "hr", status = "aktiv" }));
    }
}
