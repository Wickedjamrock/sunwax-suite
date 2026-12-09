using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Sunwax.Core.Audit;
using Sunwax.Core.Database;
using Sunwax.Core.Modules;
using Sunwax.Core.Profiles;
using Sunwax.Sdk;
using Sunwax.SharedKernel;

namespace Sunwax.Core.Tenants;

public sealed record LegalForm(string Code, string Name, string EquityKind, bool CommercialRegister);

public sealed record CreateTenantRequest(
    string Name, string ProfileId, string? LegalForm = null, string? Uid = null,
    string? VatNumber = null, string? Canton = null, int FiscalYearStartMonth = 1);

public sealed record ChangeLegalFormRequest(string LegalForm, string Reason);

public sealed record Tenant(
    Guid Id, string Name, string LegalForm, string? Uid, string? VatNumber, string? Canton,
    string BaseCurrency, string Locale, int FiscalYearStartMonth, string ProfileId, int Version);

public sealed partial class TenantService(
    DbSession db, TenantContext tenant, IAuditLog audit, IEventPublisher events,
    ProfileCatalog profiles, TenantModuleService modules)
{
    public async Task<IReadOnlyList<LegalForm>> LegalFormsAsync(CancellationToken ct)
    {
        var conn = await db.ConnectionAsync(ct);
        return (await conn.QueryAsync<LegalForm>(
            "select code, name, equity_kind as EquityKind, commercial_register as CommercialRegister from core.legal_forms order by sort_order",
            transaction: db.Transaction)).ToList();
    }

    public async Task<Tenant> CreateAsync(CreateTenantRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Name))
            throw new DomainException("name_required", "Firmenname fehlt.");
        if (req.Uid is not null && !UidPattern().IsMatch(req.Uid))
            throw new DomainException("invalid_uid", "UID muss das Format CHE-123.456.789 haben.");
        if (req.Canton is not null && !CantonPattern().IsMatch(req.Canton.ToUpperInvariant()))
            throw new DomainException("invalid_canton", "Kanton muss als zweistelliges Kürzel angegeben werden, z. B. BL.");
        if (req.FiscalYearStartMonth is < 1 or > 12)
            throw new DomainException("invalid_fiscal_year_start", "Beginn des Geschäftsjahres muss ein Monat zwischen 1 und 12 sein.");

        var profile = profiles.Get(req.ProfileId);
        var legalForm = req.LegalForm ?? profile.DefaultLegalForm;
        await EnsureLegalFormAsync(legalForm, ct);

        var id = Guid.CreateVersion7();
        tenant.TenantId = id;
        await db.SetTenantAsync(id, ct);
        var conn = await db.ConnectionAsync(ct);

        await conn.ExecuteAsync("""
            insert into core.tenants (id, name, legal_form, uid, vat_number, canton, fiscal_year_start_month, profile_id, settings)
            values (@id, @Name, @legalForm, @Uid, @VatNumber, @Canton, @FiscalYearStartMonth, @ProfileId, cast(@settings as jsonb))
            """,
            new
            {
                id, req.Name, legalForm, req.Uid, req.VatNumber, Canton = req.Canton?.ToUpperInvariant(),
                req.FiscalYearStartMonth, req.ProfileId,
                settings = JsonSerializer.Serialize(profile.Settings),
            }, db.Transaction);

        var created = await GetAsync(ct);
        await audit.WriteAsync(new AuditEntry("tenant.created", "core.tenant", id.ToString(), After: created), ct);
        await events.PublishAsync("core.tenant.created", new { tenantId = id, req.ProfileId, legalForm }, ct: ct);

        foreach (var moduleId in profile.Modules)
            await modules.EnableAsync(moduleId, ct);

        return created;
    }

    public Task<Tenant> GetAsync(CancellationToken ct) => GetAsync(forUpdate: false, ct);

    private async Task<Tenant> GetAsync(bool forUpdate, CancellationToken ct)
    {
        var tenantId = tenant.RequireTenant();
        var conn = await db.ConnectionAsync(ct);
        return await conn.QuerySingleOrDefaultAsync<Tenant>($"""
            select id, name, legal_form as LegalForm, uid, vat_number as VatNumber, canton,
                   base_currency as BaseCurrency, locale, fiscal_year_start_month as FiscalYearStartMonth,
                   profile_id as ProfileId, version
            from core.tenants where id = @tenantId {(forUpdate ? "for update" : "")}
            """, new { tenantId }, db.Transaction)
            ?? throw new NotFoundException("Mandant nicht gefunden.");
    }

    /// <summary>Rechtsform ändern (z. B. Umwandlung GmbH → AG). Begründung ist Pflicht.</summary>
    public async Task<Tenant> ChangeLegalFormAsync(ChangeLegalFormRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Reason))
            throw new DomainException("reason_required", "Für die Änderung der Rechtsform ist eine Begründung nötig.");
        await EnsureLegalFormAsync(req.LegalForm, ct);

        // Zeile sperren, damit parallele Änderungen nicht mit veraltetem Vorher-Wert protokolliert werden
        var before = await GetAsync(forUpdate: true, ct);
        if (before.LegalForm == req.LegalForm) return before;

        var conn = await db.ConnectionAsync(ct);
        await conn.ExecuteAsync(
            "update core.tenants set legal_form = @LegalForm, version = version + 1 where id = @Id",
            new { req.LegalForm, before.Id }, db.Transaction);

        var after = await GetAsync(ct);
        await audit.WriteAsync(new AuditEntry("tenant.legal_form_changed", "core.tenant", before.Id.ToString(),
            Before: new { before.LegalForm }, After: new { after.LegalForm }, Reason: req.Reason), ct);
        await events.PublishAsync("core.tenant.legal_form_changed",
            new { tenantId = before.Id, from = before.LegalForm, to = after.LegalForm }, ct: ct);
        return after;
    }

    private async Task EnsureLegalFormAsync(string code, CancellationToken ct)
    {
        var conn = await db.ConnectionAsync(ct);
        var exists = await conn.ExecuteScalarAsync<bool>(
            "select exists (select 1 from core.legal_forms where code = @code)", new { code }, db.Transaction);
        if (!exists) throw new DomainException("unknown_legal_form", $"Rechtsform '{code}' ist unbekannt.");
    }

    [GeneratedRegex(@"^CHE-\d{3}\.\d{3}\.\d{3}$")]
    private static partial Regex UidPattern();

    [GeneratedRegex("^(AG|AI|AR|BE|BL|BS|FR|GE|GL|GR|JU|LU|NE|NW|OW|SG|SH|SO|SZ|TG|TI|UR|VD|VS|ZG|ZH)$")]
    private static partial Regex CantonPattern();
}
