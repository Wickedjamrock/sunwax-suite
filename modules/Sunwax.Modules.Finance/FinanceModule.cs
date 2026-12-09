using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Sunwax.Sdk;

namespace Sunwax.Modules.Finance;

public sealed class FinanceModule : IModule
{
    public ModuleManifest Manifest { get; } = new()
    {
        Id = "finance",
        Name = "Finanzen",
        Version = "0.1.0",
        Permissions =
        [
            new("finance.account.read", "Kontenplan ansehen"),
            new("finance.account.manage", "Kontenplan bearbeiten"),
            new("finance.journal.read", "Journal ansehen"),
            new("finance.journal.post", "Buchungen erfassen"),
            new("finance.journal.reverse", "Buchungen stornieren"),
            new("finance.period.close", "Perioden abschliessen"),
            new("finance.vendor_invoice.approve", "Kreditorenrechnungen freigeben"),
        ],
        PublishesEvents = ["finance.journal.posted", "finance.invoice.issued", "finance.invoice.paid"],
        Settings =
        [
            new("finance.vat.method", "enum", "effective", "MWST-Abrechnungsmethode", ["effective", "net_tax_rate", "flat_rate"]),
            new("finance.vat.period", "enum", "quarterly", "MWST-Abrechnungsperiode", ["quarterly", "semiannual", "monthly", "annual"]),
            new("finance.chart_of_accounts", "string", "kmu_kontenrahmen", "Vorlage Kontenplan"),
            new("finance.cost_dimensions", "string", "", "Kostendimensionen, kommagetrennt"),
        ],
        Menu = [new("Finanzen", "/finance", "wallet")],
    };

    public void MapEndpoints(IEndpointRouteBuilder routes)
    {
        // Platzhalter bis Woche 2: zeigt, dass das Modul angeschlossen und für den Mandanten aktiv ist
        routes.MapGet("/status", () => Results.Ok(new { module = "finance", status = "aktiv" }));
    }
}
