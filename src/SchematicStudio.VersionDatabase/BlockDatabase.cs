using System.Text.Json;
using SchematicStudio.Core.Versions;

namespace SchematicStudio.VersionDatabase;

/// <summary>
/// Base de datos de versiones y bloques. Se construye a partir de los .jar oficiales instalados
/// (1.14+) y de la tabla legacy (1.8–1.12.2), y se guarda en caché en
/// %APPDATA%\SchematicStudio\blockdb.json. Se reconstruye cuando cambian los .jar instalados.
/// </summary>
public sealed class BlockDatabase
{
    public const int CacheFormat = 4;

    public BlockDatabase(IEnumerable<GameVersion> versions, Dictionary<string, BlockVisual> visuals, string? visualsSource,
        Dictionary<string, HashSet<string>>? properties = null)
    {
        Versions = versions.OrderBy(v => v.DataVersion).ThenBy(v => v.Id, StringComparer.Ordinal).ToList();
        Visuals = visuals;
        VisualsSource = visualsSource;
        Properties = properties ?? new Dictionary<string, HashSet<string>>();
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, BlockSchema> _schemas = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> _generationLocks = new();

    /// <summary>Catálogo oficial de la versión si ya está generado (memoria o caché en disco); si no, null.</summary>
    public BlockSchema? Schema(GameVersion version)
    {
        if (version.IsLegacy) return null;
        if (_schemas.TryGetValue(version.Id, out var s)) return s;
        s = BlockReports.TryLoadCached(version.Id);
        if (s is not null) _schemas[version.Id] = s;
        return s;
    }

    /// <summary>
    /// Asegura el catálogo oficial de la versión, generándolo con el propio juego si hace falta (unos segundos,
    /// solo la primera vez). Devuelve null si no es posible (p. ej. sin Java instalado); el motivo va en <paramref name="error"/>.
    /// </summary>
    public BlockSchema? EnsureSchema(GameVersion version, out string? error, CancellationToken ct = default)
    {
        error = null;
        if (version.IsLegacy) return null;
        if (Schema(version) is { } cached) return cached;
        // Una sola generación por versión a la vez; quien espera reutiliza el resultado del primero.
        var gate = _generationLocks.GetOrAdd(version.Id, _ => new object());
        try
        {
            lock (gate)
            {
                if (Schema(version) is { } ready) return ready;
                var s = BlockReports.Generate(version, ct);
                _schemas[version.Id] = s;
                return s;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or JsonException
                                       or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            error = ex.Message;
            return null;
        }
    }

    /// <summary>Propiedades conocidas de cada bloque (de sus blockstates); vacío si no se conocen.</summary>
    public IReadOnlyDictionary<string, HashSet<string>> Properties { get; }

    /// <summary>
    /// Indica si el bloque tiene la propiedad. Si no hay datos del bloque devuelve null (desconocido).
    /// «waterlogged» no aparece en los blockstates (no cambia el modelo), así que se trata aparte.
    /// </summary>
    public bool? HasProperty(string block, string property) =>
        Properties.TryGetValue(block, out var set) ? set.Contains(property) : null;

    /// <summary>Versiones ordenadas de la más antigua a la más reciente.</summary>
    public IReadOnlyList<GameVersion> Versions { get; }

    /// <summary>Colores medidos por bloque (nombres actuales).</summary>
    public IReadOnlyDictionary<string, BlockVisual> Visuals { get; }

    /// <summary>Versión cuyo .jar se ha usado para medir los colores.</summary>
    public string? VisualsSource { get; }

    public GameVersion? Find(string id) => Versions.FirstOrDefault(v => v.Id == id);

    public BlockVisual? Visual(string name) => Visuals.GetValueOrDefault(name);

    /// <summary>Versión registrada más cercana (igual o anterior) a un DataVersion.</summary>
    public GameVersion? ForDataVersion(int dataVersion)
    {
        if (dataVersion <= 0) return Find("1.12.2");
        return Versions.LastOrDefault(v => v.DataVersion > 0 && v.DataVersion <= dataVersion) ?? Versions.FirstOrDefault(v => !v.IsLegacy);
    }

    /// <summary>Primera versión registrada que contiene el bloque.</summary>
    public GameVersion? IntroducedIn(string name) => Versions.FirstOrDefault(v => v.Contains(name));

    /// <summary>Texto para la interfaz: «1.20» o «1.8.9 o anterior».</summary>
    public string DescribeAvailability(string name)
    {
        var first = IntroducedIn(name);
        if (first is null) return "No existe en ninguna versión registrada";
        return first == Versions[0] ? $"{first.Id} o anterior" : first.Id;
    }

    /// <summary>Registra las versiones en la tabla de nombres de DataVersion del núcleo.</summary>
    public void RegisterVersionNames() =>
        MinecraftVersions.Register(Versions.Where(v => v.DataVersion > 0).Select(v => new MinecraftVersions.KnownVersion(v.DataVersion, v.Id)));

    // ------------------------------------------------------------------ caché

    private sealed record CacheVersion(string Id, int DataVersion, bool IsLegacy, string Source, List<string> Blocks);
    private sealed record CacheFile(int Format, List<string> Fingerprints, string? VisualsSource, List<CacheVersion> Versions, List<BlockVisual> Visuals,
        Dictionary<string, List<string>>? Properties = null);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public void Save(string path, IReadOnlyList<string> fingerprints)
    {
        var file = new CacheFile(CacheFormat, fingerprints.ToList(), VisualsSource,
            Versions.Where(v => !v.IsLegacy).Select(v => new CacheVersion(v.Id, v.DataVersion, v.IsLegacy, v.Source, v.Blocks.Order(StringComparer.Ordinal).ToList())).ToList(),
            Visuals.Values.OrderBy(v => v.Name, StringComparer.Ordinal).ToList(),
            Properties.ToDictionary(kv => kv.Key, kv => kv.Value.Order(StringComparer.Ordinal).ToList()));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(file, JsonOptions));
        File.Move(tmp, path, overwrite: true);
    }

    public static BlockDatabase? TryLoad(string path, IReadOnlyList<string> fingerprints)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var file = JsonSerializer.Deserialize<CacheFile>(File.ReadAllText(path), JsonOptions);
            if (file is null || file.Format != CacheFormat || !file.Fingerprints.SequenceEqual(fingerprints)) return null;
            var versions = file.Versions.Select(v => new GameVersion
            {
                Id = v.Id, DataVersion = v.DataVersion, IsLegacy = false, Source = v.Source,
                Blocks = new HashSet<string>(v.Blocks, StringComparer.Ordinal),
            }).Concat(LegacyVersions.Create());
            return new BlockDatabase(versions, file.Visuals.ToDictionary(v => v.Name, StringComparer.Ordinal), file.VisualsSource,
                file.Properties?.ToDictionary(kv => kv.Key, kv => kv.Value.ToHashSet(StringComparer.Ordinal)));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }
}
