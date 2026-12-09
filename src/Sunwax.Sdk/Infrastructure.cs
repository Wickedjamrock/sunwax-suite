using Npgsql;

namespace Sunwax.Sdk;

/// <summary>Aktueller Mandant der Anfrage.</summary>
public interface ITenantContext
{
    Guid? TenantId { get; }
    Guid RequireTenant();
}

/// <summary>
/// Datenbank-Sitzung pro Anfrage: eine Verbindung, eine Transaktion,
/// Mandant ist per set_config gesetzt, damit Row-Level-Security greift.
/// </summary>
public interface IDbSession
{
    Task<NpgsqlConnection> ConnectionAsync(CancellationToken ct = default);
    NpgsqlTransaction? Transaction { get; }
    /// <summary>Wechselt den Mandanten innerhalb der laufenden Transaktion (nur Core, z. B. beim Anlegen).</summary>
    Task SetTenantAsync(Guid tenantId, CancellationToken ct = default);
}

/// <summary>Schreibt fachliche Events in die Outbox, in derselben Transaktion wie die Daten.</summary>
public interface IEventPublisher
{
    Task PublishAsync(string type, object data, int version = 1, CancellationToken ct = default);
}

/// <summary>Revisionssicheres Protokoll (Hash-Kette pro Mandant).</summary>
public interface IAuditLog
{
    Task WriteAsync(AuditEntry entry, CancellationToken ct = default);
}

public sealed record AuditEntry(
    string Action,
    string Entity,
    string EntityId,
    object? Before = null,
    object? After = null,
    string? Reason = null);
