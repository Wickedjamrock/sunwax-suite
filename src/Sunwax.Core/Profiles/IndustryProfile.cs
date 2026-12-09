using Sunwax.SharedKernel;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Sunwax.Core.Profiles;

/// <summary>Branchenprofil wie in profiles/{id}/profile.yaml abgelegt.</summary>
public sealed class IndustryProfileFile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string? Extends { get; set; }
    public bool? Regulated { get; set; }
    public string? DefaultLegalForm { get; set; }
    public List<string> Modules { get; set; } = [];
    public Dictionary<string, string> Settings { get; set; } = [];
    public Dictionary<string, string> Terminology { get; set; } = [];
}

/// <summary>Aufgelöstes Profil (Vererbungskette zusammengeführt).</summary>
public sealed record IndustryProfile(
    string Id,
    string Name,
    string Description,
    IReadOnlyList<string> Chain,
    bool Regulated,
    string DefaultLegalForm,
    IReadOnlyList<string> Modules,
    IReadOnlyDictionary<string, string> Settings,
    IReadOnlyDictionary<string, string> Terminology);

public sealed class ProfileCatalog
{
    private readonly Dictionary<string, IndustryProfile> _resolved;

    public ProfileCatalog(string directory)
    {
        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(UnderscoredNamingConvention.Instance)
            .Build();

        var files = Directory.Exists(directory)
            ? Directory.GetFiles(directory, "profile.yaml", SearchOption.AllDirectories)
                .Select(f => deserializer.Deserialize<IndustryProfileFile>(File.ReadAllText(f)))
                .ToDictionary(p => p.Id)
            : [];

        _resolved = files.Keys.ToDictionary(id => id, id => Resolve(id, files));
    }

    public IReadOnlyCollection<IndustryProfile> All => _resolved.Values.OrderBy(p => p.Name).ToList();

    public IndustryProfile Get(string id) =>
        _resolved.TryGetValue(id, out var p)
            ? p
            : throw new DomainException("unknown_profile", $"Branchenprofil '{id}' existiert nicht.");

    private static IndustryProfile Resolve(string id, IReadOnlyDictionary<string, IndustryProfileFile> files)
    {
        // Kette von der Basis zum spezifischen Profil, z. B. [kmu_basis, oev_reguliert]
        var chain = new List<IndustryProfileFile>();
        var seen = new HashSet<string>();
        for (string? cur = id; cur is not null; cur = files[cur].Extends)
        {
            if (!seen.Add(cur)) throw new InvalidOperationException($"Zyklische Profilvererbung bei '{cur}'.");
            if (!files.ContainsKey(cur)) throw new InvalidOperationException($"Basisprofil '{cur}' fehlt.");
            chain.Insert(0, files[cur]);
        }

        var modules = new List<string>();
        var settings = new Dictionary<string, string>();
        var terms = new Dictionary<string, string>();
        bool regulated = false;
        string legalForm = "gmbh";
        foreach (var p in chain)
        {
            foreach (var m in p.Modules.Where(m => !modules.Contains(m))) modules.Add(m);
            foreach (var (k, v) in p.Settings) settings[k] = v;
            foreach (var (k, v) in p.Terminology) terms[k] = v;
            regulated = p.Regulated ?? regulated;
            legalForm = p.DefaultLegalForm ?? legalForm;
        }

        var self = files[id];
        return new IndustryProfile(id, self.Name, self.Description, chain.Select(c => c.Id).ToList(),
            regulated, legalForm, modules, settings, terms);
    }
}
