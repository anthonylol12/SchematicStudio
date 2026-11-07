namespace SchematicStudio.VersionDatabase;

public sealed record DatabaseBuildProgress(string Stage, double Fraction);

/// <summary>Busca los .jar oficiales instalados y construye (o carga de caché) la base de datos.</summary>
public static class BlockDatabaseBuilder
{
    public static string DefaultCachePath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SchematicStudio", "blockdb.json");

    /// <summary>Carpetas habituales de instalación: launcher oficial y CurseForge.</summary>
    public static IReadOnlyList<string> DefaultVersionFolders { get; } =
    [
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft", "versions"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "curseforge", "minecraft", "Install", "versions"),
    ];

    /// <summary>Lista los .jar candidatos (uno por carpeta de versión, con el mismo nombre que la carpeta).</summary>
    public static List<string> FindClientJars(IEnumerable<string>? folders = null)
    {
        var jars = new List<string>();
        foreach (var folder in folders ?? DefaultVersionFolders)
        {
            if (!Directory.Exists(folder)) continue;
            foreach (var dir in Directory.EnumerateDirectories(folder))
            {
                var name = Path.GetFileName(dir);
                var jar = Path.Combine(dir, name + ".jar");
                if (File.Exists(jar) && new FileInfo(jar).Length > 1_000_000) jars.Add(jar);
            }
        }
        // Primero los .jar oficiales; los de OptiFine/Fabric/Forge repiten versión y se descartan al deduplicar.
        static bool IsModded(string j) =>
            new[] { "optifine", "fabric", "forge", "quilt" }.Any(m => Path.GetFileName(j).Contains(m, StringComparison.OrdinalIgnoreCase));
        return jars.OrderBy(IsModded).ThenBy(j => j, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static List<string> Fingerprints(IEnumerable<string> jars) =>
        jars.Select(j => { var fi = new FileInfo(j); return $"{fi.FullName}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}"; }).ToList();

    public static Task<BlockDatabase> LoadOrBuildAsync(IProgress<DatabaseBuildProgress>? progress = null, CancellationToken ct = default,
        IEnumerable<string>? folders = null, string? cachePath = null) =>
        Task.Run(() => LoadOrBuild(progress, ct, folders, cachePath), ct);

    public static BlockDatabase LoadOrBuild(IProgress<DatabaseBuildProgress>? progress = null, CancellationToken ct = default,
        IEnumerable<string>? folders = null, string? cachePath = null)
    {
        cachePath ??= DefaultCachePath;
        var jars = FindClientJars(folders);
        var fingerprints = Fingerprints(jars);
        var cached = BlockDatabase.TryLoad(cachePath, fingerprints);
        if (cached is not null) return cached;

        var db = Build(jars, progress, ct);
        try { db.Save(cachePath, fingerprints); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* sin caché: se recalculará */ }
        return db;
    }

    public static BlockDatabase Build(IReadOnlyList<string> jars, IProgress<DatabaseBuildProgress>? progress = null, CancellationToken ct = default)
    {
        var versions = new Dictionary<string, GameVersion>(StringComparer.Ordinal);
        var jarOf = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < jars.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new DatabaseBuildProgress($"Leyendo {Path.GetFileName(jars[i])}", 0.6 * i / Math.Max(1, jars.Count)));
            ClientJarReader.JarVersion? v;
            try { v = ClientJarReader.ReadVersion(jars[i]); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException) { continue; }
            // Los .jar de Fabric/Forge/OptiFine repiten el id de la versión base: se queda el primero.
            if (v is null || versions.ContainsKey(v.Id)) continue;
            versions[v.Id] = new GameVersion { Id = v.Id, DataVersion = v.DataVersion, IsLegacy = false, Source = jars[i], Blocks = v.Blocks };
            jarOf[v.Id] = jars[i];
        }

        // Los colores se miden con la versión más reciente instalada (contiene casi todos los bloques).
        var newest = versions.Values.OrderByDescending(v => v.DataVersion).FirstOrDefault();
        var visuals = new Dictionary<string, BlockVisual>(StringComparer.Ordinal);
        var properties = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        if (newest is not null)
        {
            progress?.Report(new DatabaseBuildProgress($"Midiendo colores de las texturas de {newest.Id}", 0.65));
            visuals = ClientJarReader.ReadVisuals(jarOf[newest.Id], ct);
            properties = ClientJarReader.ReadPropertyNames(jarOf[newest.Id], ct);
        }
        progress?.Report(new DatabaseBuildProgress("Base de datos lista", 1));

        foreach (var legacy in LegacyVersions.Create())
            versions.TryAdd(legacy.Id, legacy);
        return new BlockDatabase(versions.Values, visuals, newest?.Id, properties);
    }
}
