using Npgsql;
using Sunwax.Sdk;

namespace Sunwax.Core.Database;

/// <summary>
/// Eine Verbindung und Transaktion pro Anfrage. Commit erfolgt durch die
/// UnitOfWork-Middleware, wenn die Anfrage erfolgreich war.
/// </summary>
public sealed class DbSession(NpgsqlDataSource dataSource, ITenantContext tenant) : IDbSession, IAsyncDisposable
{
    private NpgsqlConnection? _connection;

    public NpgsqlTransaction? Transaction { get; private set; }
    public bool IsOpen => _connection is not null;

    public async Task<NpgsqlConnection> ConnectionAsync(CancellationToken ct = default)
    {
        if (_connection is not null) return _connection;

        _connection = await dataSource.OpenConnectionAsync(ct);
        Transaction = await _connection.BeginTransactionAsync(ct);
        if (tenant.TenantId is { } id)
            await ApplyTenantAsync(id, ct);
        return _connection;
    }

    /// <summary>Wechselt den Mandanten innerhalb der laufenden Transaktion. Nur für den Core (z. B. beim Anlegen).</summary>
    internal async Task SetTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        await ConnectionAsync(ct);
        await ApplyTenantAsync(tenantId, ct);
    }

    private async Task ApplyTenantAsync(Guid tenantId, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("select set_config('app.tenant_id', @t, true)", _connection, Transaction);
        cmd.Parameters.AddWithValue("t", tenantId.ToString());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task CommitAsync(CancellationToken ct = default)
    {
        if (Transaction is not null) await Transaction.CommitAsync(ct);
    }

    public async Task RollbackAsync(CancellationToken ct = default)
    {
        if (Transaction is not null) await Transaction.RollbackAsync(ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (Transaction is not null) await Transaction.DisposeAsync();
        if (_connection is not null) await _connection.DisposeAsync();
    }
}
