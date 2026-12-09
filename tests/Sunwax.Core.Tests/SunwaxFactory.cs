using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Sunwax.Sdk;

namespace Sunwax.Core.Tests;

/// <summary>
/// Startet die API gegen eine frische Test-Datenbank (echtes PostgreSQL).
/// Verbindung über Umgebungsvariable SUNWAX_TEST_DB, Standard: lokaler Benutzer sunwax.
/// </summary>
public sealed class SunwaxFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private static readonly string BaseConnection =
        Environment.GetEnvironmentVariable("SUNWAX_TEST_DB")
        ?? "Host=localhost;Port=5432;Username=sunwax;Password=sunwax";

    private readonly string _database = "sunwax_test_" + Guid.NewGuid().ToString("N")[..12];

    public string ConnectionString => new NpgsqlConnectionStringBuilder(BaseConnection) { Database = _database, Pooling = false }.ToString();

    public async Task InitializeAsync()
    {
        await using var conn = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(BaseConnection) { Database = "postgres" }.ToString());
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"create database {_database}", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Sunwax:AllowHeaderIdentity", "true");
        builder.UseSetting("ConnectionStrings:Sunwax", ConnectionString);
        builder.ConfigureServices(s => s.AddSingleton<IModule>(new ProbeModule()));
        builder.UseSetting("Sunwax:ProfilesDirectory", Path.Combine(RepoRoot(), "profiles"));
    }

    public HttpClient ClientFor(Guid? tenantId, string actor = "test")
    {
        var c = CreateClient();
        if (tenantId is not null) c.DefaultRequestHeaders.Add("X-Tenant-Id", tenantId.ToString());
        c.DefaultRequestHeaders.Add("X-Actor", actor);
        return c;
    }

    public async Task<Guid> CreateTenantAsync(string name, string profile, string? legalForm = null)
    {
        var res = await ClientFor(null).PostAsJsonAsync("/api/v1/core/tenants",
            new { name, profileId = profile, legalForm });
        res.EnsureSuccessStatusCode();
        var t = await res.Content.ReadFromJsonAsync<TenantDto>();
        return t!.Id;
    }

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        await using var conn = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(BaseConnection) { Database = "postgres" }.ToString());
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"drop database if exists {_database} with (force)", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Sunwax.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository-Wurzel nicht gefunden.");
    }
}

public sealed record TenantDto(Guid Id, string Name, string LegalForm, string ProfileId, int Version);
public sealed record ModuleDto(string Id, string Name, string Version, bool Enabled, int? LicensedSeats);
public sealed record AuditDto(long Seq, string Actor, string Action, string Entity, string EntityId, string? Reason, string Hash);
public sealed record VerifyDto(bool Valid, long Entries, long? FirstBrokenSeq);
