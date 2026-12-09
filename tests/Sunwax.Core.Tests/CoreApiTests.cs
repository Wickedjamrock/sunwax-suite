using System.Net;
using System.Net.Http.Json;
using Npgsql;

namespace Sunwax.Core.Tests;

public sealed class CoreApiTests(SunwaxFactory app) : IClassFixture<SunwaxFactory>
{
    [Fact]
    public async Task Legal_forms_contain_swiss_standard_forms()
    {
        var forms = await app.ClientFor(null).GetFromJsonAsync<List<Dictionary<string, object>>>("/api/v1/core/legal-forms");
        var codes = forms!.Select(f => f["code"].ToString()).ToList();
        Assert.Contains("ag", codes);
        Assert.Contains("gmbh", codes);
        Assert.Contains("einzelunternehmen", codes);
        Assert.Contains("genossenschaft", codes);
        Assert.Equal(11, codes.Count);
    }

    [Fact]
    public async Task Creating_tenant_with_oev_profile_enables_profile_modules_and_uses_profile_legal_form()
    {
        var id = await app.CreateTenantAsync("Transport Muster AG", "oev_reguliert");
        var client = app.ClientFor(id);

        var tenant = await client.GetFromJsonAsync<TenantDto>("/api/v1/core/tenant");
        Assert.Equal("ag", tenant!.LegalForm);

        var modules = await client.GetFromJsonAsync<List<ModuleDto>>("/api/v1/core/modules");
        Assert.True(modules!.Single(m => m.Id == "finance").Enabled);
        Assert.True(modules!.Single(m => m.Id == "hr").Enabled);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/hr/status")).StatusCode);
    }

    [Fact]
    public async Task Module_endpoints_are_blocked_until_module_is_enabled_and_dependencies_follow()
    {
        var id = await app.CreateTenantAsync("Startup GmbH", "kmu_basis");
        var client = app.ClientFor(id);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/finance/status")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/hr/status")).StatusCode);

        (await client.PostAsync("/api/v1/core/modules/hr/enable", null)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/hr/status")).StatusCode);
    }

    [Fact]
    public async Task Legal_form_change_requires_reason_and_is_audited()
    {
        var id = await app.CreateTenantAsync("Schreinerei Holz GmbH", "schreinerei");
        var client = app.ClientFor(id, actor: "christoph");

        var noReason = await client.PutAsJsonAsync("/api/v1/core/tenant/legal-form", new { legalForm = "ag", reason = "" });
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);

        var unknown = await client.PutAsJsonAsync("/api/v1/core/tenant/legal-form", new { legalForm = "llc", reason = "x" });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);

        var ok = await client.PutAsJsonAsync("/api/v1/core/tenant/legal-form", new { legalForm = "ag", reason = "Umwandlung GmbH in AG gemäss GV-Beschluss" });
        ok.EnsureSuccessStatusCode();
        Assert.Equal("ag", (await ok.Content.ReadFromJsonAsync<TenantDto>())!.LegalForm);

        var audit = await client.GetFromJsonAsync<List<AuditDto>>("/api/v1/core/audit");
        var entry = audit!.First(a => a.Action == "tenant.legal_form_changed");
        Assert.Equal("user:christoph", entry.Actor);
        Assert.Contains("GV-Beschluss", entry.Reason);

        var verify = await client.GetFromJsonAsync<VerifyDto>("/api/v1/core/audit/verify");
        Assert.True(verify!.Valid);
    }

    [Theory]
    [InlineData("/api/v1/probe/write-then-throw")]
    [InlineData("/api/v1/probe/write-then-400")]
    public async Task Failed_request_rolls_back_writes_already_made(string path)
    {
        var id = await app.CreateTenantAsync("Rollback AG", "kmu_basis", "ag");
        var client = app.ClientFor(id);
        (await client.PostAsync("/api/v1/core/modules/probe/enable", null)).EnsureSuccessStatusCode();
        var before = (await client.GetFromJsonAsync<List<AuditDto>>("/api/v1/core/audit"))!.Count;

        var res = await client.PostAsync(path, null);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);

        var audit = await client.GetFromJsonAsync<List<AuditDto>>("/api/v1/core/audit");
        Assert.Equal(before, audit!.Count);
        Assert.DoesNotContain(audit, a => a.Action == "probe.written");
    }

    [Fact]
    public async Task Successful_module_request_is_committed()
    {
        var id = await app.CreateTenantAsync("Commit AG", "kmu_basis", "ag");
        var client = app.ClientFor(id);
        (await client.PostAsync("/api/v1/core/modules/probe/enable", null)).EnsureSuccessStatusCode();
        (await client.PostAsync("/api/v1/probe/write-ok", null)).EnsureSuccessStatusCode();
        var audit = await client.GetFromJsonAsync<List<AuditDto>>("/api/v1/core/audit");
        Assert.Contains(audit!, a => a.Action == "probe.written");
    }

    [Fact]
    public async Task License_can_be_changed_repeatedly()
    {
        var id = await app.CreateTenantAsync("Lizenz AG", "kmu_basis", "ag");
        var client = app.ClientFor(id);
        (await client.PutAsJsonAsync("/api/v1/core/modules/finance/license", new { seats = 5 })).EnsureSuccessStatusCode();
        (await client.PutAsJsonAsync("/api/v1/core/modules/finance/license", new { seats = 8 })).EnsureSuccessStatusCode();
        var modules = await client.GetFromJsonAsync<List<ModuleDto>>("/api/v1/core/modules");
        Assert.Equal(8, modules!.Single(m => m.Id == "finance").LicensedSeats);
    }

    [Fact]
    public async Task Unknown_tenant_returns_not_found_instead_of_server_error()
    {
        var client = app.ClientFor(Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/api/v1/core/modules/finance/enable", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync("/api/v1/core/modules/finance/license", new { seats = 1 })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/core/tenant")).StatusCode);
    }

    [Theory]
    [InlineData("XX", 1)]
    [InlineData("BL", 13)]
    public async Task Invalid_canton_or_fiscal_month_is_a_client_error(string canton, int month)
    {
        var res = await app.ClientFor(null).PostAsJsonAsync("/api/v1/core/tenants",
            new { name = "Falsch AG", profileId = "kmu_basis", canton, fiscalYearStartMonth = month });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Missing_entries_at_the_end_of_the_audit_chain_are_detected()
    {
        var id = await app.CreateTenantAsync("Kette AG", "oev_reguliert");
        var client = app.ClientFor(id);
        var count = (await client.GetFromJsonAsync<VerifyDto>("/api/v1/core/audit/verify"))!.Entries;

        await using var conn = new NpgsqlConnection(app.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"""
            select set_config('app.tenant_id', '{id}', false);
            alter table core.audit_log disable trigger audit_log_no_update;
            delete from core.audit_log where seq = {count};
            alter table core.audit_log enable trigger audit_log_no_update;
            """, conn);
        await cmd.ExecuteNonQueryAsync();

        var verify = await client.GetFromJsonAsync<VerifyDto>("/api/v1/core/audit/verify");
        Assert.False(verify!.Valid);
        Assert.Equal(count, verify.FirstBrokenSeq);
    }

    [Fact]
    public async Task Tenants_cannot_see_each_others_data()
    {
        var a = await app.CreateTenantAsync("Firma A AG", "kmu_basis");
        var b = await app.CreateTenantAsync("Firma B AG", "kmu_basis");

        var auditB = await app.ClientFor(b).GetFromJsonAsync<List<AuditDto>>("/api/v1/core/audit");
        Assert.DoesNotContain(auditB!, e => e.EntityId == a.ToString());

        // Auch direkt in der Datenbank: mit Mandant B gesetzt sind Daten von A unsichtbar
        await using var conn = new NpgsqlConnection(app.ConnectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using (var set = new NpgsqlCommand($"select set_config('app.tenant_id', '{b}', true)", conn, tx))
            await set.ExecuteNonQueryAsync();
        await using var q = new NpgsqlCommand(
            $"select (select count(*) from core.tenants where id = '{a}') + (select count(*) from core.audit_log where tenant_id = '{a}')", conn, tx);
        Assert.Equal(0L, (long)(await q.ExecuteScalarAsync())!);

        // Ohne gesetzten Mandanten ist gar nichts sichtbar
        await using (var clear = new NpgsqlCommand("select set_config('app.tenant_id', '', true)", conn, tx))
            await clear.ExecuteNonQueryAsync();
        await using var all = new NpgsqlCommand("select count(*) from core.tenants", conn, tx);
        Assert.Equal(0L, (long)(await all.ExecuteScalarAsync())!);
    }

    [Fact]
    public async Task Audit_log_cannot_be_updated_and_tampering_is_detected()
    {
        var id = await app.CreateTenantAsync("Revision AG", "oev_reguliert");
        var client = app.ClientFor(id);

        await using var conn = new NpgsqlConnection(app.ConnectionString);
        await conn.OpenAsync();
        await using (var set = new NpgsqlCommand($"select set_config('app.tenant_id', '{id}', false)", conn))
            await set.ExecuteNonQueryAsync();

        await using (var upd = new NpgsqlCommand("update core.audit_log set actor = 'hacker' where seq = 1", conn))
            await Assert.ThrowsAsync<PostgresException>(() => upd.ExecuteNonQueryAsync());

        // Selbst wenn jemand mit Admin-Rechten den Schutz umgeht, bricht die Hash-Kette
        await using (var tamper = new NpgsqlCommand("""
            alter table core.audit_log disable trigger audit_log_no_update;
            update core.audit_log set actor = 'hacker' where seq = 2;
            alter table core.audit_log enable trigger audit_log_no_update;
            """, conn))
            await tamper.ExecuteNonQueryAsync();

        var verify = await client.GetFromJsonAsync<VerifyDto>("/api/v1/core/audit/verify");
        Assert.False(verify!.Valid);
        Assert.Equal(2, verify.FirstBrokenSeq);
    }

    [Fact]
    public async Task Creating_tenant_writes_events_to_outbox()
    {
        var id = await app.CreateTenantAsync("Event AG", "schreinerei");
        await using var conn = new NpgsqlConnection(app.ConnectionString);
        await conn.OpenAsync();
        await using var q = new NpgsqlCommand($"select string_agg(type, ',' order by occurred_at, type) from core.outbox where tenant_id = '{id}'", conn);
        var types = (string)(await q.ExecuteScalarAsync())!;
        Assert.Contains("core.tenant.created", types);
        Assert.Contains("core.module.enabled", types);
    }

    [Fact]
    public async Task Invalid_uid_is_rejected()
    {
        var res = await app.ClientFor(null).PostAsJsonAsync("/api/v1/core/tenants",
            new { name = "Falsch AG", profileId = "kmu_basis", uid = "CHE-12345" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Profiles_are_resolved_with_inheritance()
    {
        var profiles = await app.ClientFor(null).GetFromJsonAsync<List<Dictionary<string, System.Text.Json.JsonElement>>>("/api/v1/core/profiles");
        var oev = profiles!.Single(p => p["id"].GetString() == "oev_reguliert");
        Assert.True(oev["regulated"].GetBoolean());
        Assert.Equal(["kmu_basis", "oev_reguliert"], oev["chain"].EnumerateArray().Select(x => x.GetString()!).ToArray());
        Assert.Equal("true", oev["settings"].GetProperty("core.four_eyes.enabled").GetString());
    }
}
