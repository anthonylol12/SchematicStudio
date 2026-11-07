using System.Text.Json;

namespace SchematicStudio.ConversionEngine;

/// <summary>Regla personalizada: «este bloque siempre se sustituye por este otro».</summary>
public sealed record SubstitutionRule(string From, string To);

/// <summary>
/// Conjunto de reglas reutilizable entre proyectos. Se guarda en
/// %APPDATA%\SchematicStudio\rules.json y se puede exportar/importar a otro archivo.
/// </summary>
public sealed class SubstitutionRuleSet
{
    private readonly Dictionary<string, string> _rules = new(StringComparer.Ordinal);

    public static string DefaultPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SchematicStudio", "rules.json");

    public IReadOnlyCollection<SubstitutionRule> Rules => _rules.Select(kv => new SubstitutionRule(kv.Key, kv.Value)).ToList();
    public int Count => _rules.Count;

    public string? Lookup(string from) => _rules.GetValueOrDefault(from);
    public void Set(string from, string to) => _rules[from] = to;
    public bool Remove(string from) => _rules.Remove(from);

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static SubstitutionRuleSet Load(string? path = null)
    {
        var set = new SubstitutionRuleSet();
        path ??= DefaultPath;
        try
        {
            if (File.Exists(path))
                foreach (var r in JsonSerializer.Deserialize<List<SubstitutionRule>>(File.ReadAllText(path), Options) ?? [])
                    if (!string.IsNullOrWhiteSpace(r.From) && !string.IsNullOrWhiteSpace(r.To)) set.Set(r.From, r.To);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return set;
    }

    /// <summary>Guardado seguro (archivo temporal + reemplazo).</summary>
    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(Rules.OrderBy(r => r.From, StringComparer.Ordinal).ToList(), Options));
        File.Move(tmp, path, overwrite: true);
    }
}
