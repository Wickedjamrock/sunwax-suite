namespace Sunwax.Sdk;

/// <summary>
/// Selbstbeschreibung eines Moduls. Der Core liest daraus Abhängigkeiten,
/// Rechte, Events und Einstellungen.
/// </summary>
public sealed record ModuleManifest
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Version { get; init; }
    public IReadOnlyList<string> Requires { get; init; } = [];
    public IReadOnlyList<PermissionDefinition> Permissions { get; init; } = [];
    public IReadOnlyList<string> PublishesEvents { get; init; } = [];
    public IReadOnlyList<SettingDefinition> Settings { get; init; } = [];
    public IReadOnlyList<MenuEntry> Menu { get; init; } = [];
}

/// <summary>Recht im Format modul.ressource.aktion, z. B. finance.journal.post.</summary>
public sealed record PermissionDefinition(string Key, string Description);

public sealed record SettingDefinition(string Key, string Type, string? Default, string Description,
    IReadOnlyList<string>? AllowedValues = null);

public sealed record MenuEntry(string Label, string Route, string Icon);
