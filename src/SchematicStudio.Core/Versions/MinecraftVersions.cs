namespace SchematicStudio.Core.Versions;

/// <summary>
/// Correspondencia entre DataVersion y versiones publicadas de Minecraft Java Edition.
/// Solo contiene valores verificados. Las versiones posteriores a la última registrada se
/// describen como "posterior a ..." en lugar de inventar un número.
/// La base de datos completa de versiones y bloques es la Fase 2.
/// </summary>
public static class MinecraftVersions
{
    public sealed record KnownVersion(int DataVersion, string Name);

    private static readonly object Gate = new();
    // Sin inicializador: Builtin se declara más abajo y los inicializadores estáticos se ejecutan en orden.
    private static IReadOnlyList<KnownVersion>? _known;

    /// <summary>Versiones conocidas: las integradas más las registradas desde los .jar instalados.</summary>
    public static IReadOnlyList<KnownVersion> Known => _known ?? Builtin;

    /// <summary>Añade versiones leídas de fuentes oficiales (version.json de los .jar instalados).</summary>
    public static void Register(IEnumerable<KnownVersion> versions)
    {
        lock (Gate)
        {
            _known = Known.Concat(versions)
                .GroupBy(v => v.DataVersion).Select(g => g.Last())
                .OrderBy(v => v.DataVersion).ToList();
        }
    }

    private static readonly IReadOnlyList<KnownVersion> Builtin =
    [
        new(1343, "1.12.2"),
        new(1519, "1.13"),
        new(1628, "1.13.1"),
        new(1631, "1.13.2"),
        new(1952, "1.14"),
        new(1976, "1.14.4"),
        new(2225, "1.15"),
        new(2230, "1.15.2"),
        new(2566, "1.16"),
        new(2586, "1.16.5"),
        new(2724, "1.17"),
        new(2730, "1.17.1"),
        new(2860, "1.18"),
        new(2975, "1.18.2"),
        new(3105, "1.19"),
        new(3120, "1.19.2"),
        new(3218, "1.19.3"),
        new(3337, "1.19.4"),
        new(3463, "1.20"),
        new(3465, "1.20.1"),
        new(3578, "1.20.2"),
        new(3698, "1.20.3"),
        new(3700, "1.20.4"),
        new(3837, "1.20.5"),
        new(3839, "1.20.6"),
        new(3953, "1.21"),
        new(3955, "1.21.1"),
        new(4080, "1.21.2"),
        new(4082, "1.21.3"),
        new(4189, "1.21.4"),
        new(4325, "1.21.5"),
        new(4435, "1.21.6"),
        new(4438, "1.21.7"),
        new(4440, "1.21.8"),
        // Leídos de los version.json oficiales de cada versión (sin ellos, un .litematic de 1.21.11 se describía
        // como «Posterior a 1.21.8 (no registrada todavía)» si la versión no estaba instalada).
        new(4554, "1.21.9"),
        new(4556, "1.21.10"),
        new(4671, "1.21.11"),
        new(4786, "26.1"),
        new(4788, "26.1.1"),
        new(4790, "26.1.2"),
        new(4903, "26.2"),
        new(5023, "26.3"),
    ];

    public static string Describe(int dataVersion, string? hint = null)
    {
        if (dataVersion <= 0) return hint ?? "Desconocida (el archivo no indica DataVersion)";
        var exact = Known.FirstOrDefault(k => k.DataVersion == dataVersion);
        if (exact is not null) return $"{exact.Name} (DataVersion {dataVersion})";
        var below = Known.LastOrDefault(k => k.DataVersion < dataVersion);
        if (below is null) return $"Anterior a 1.12.2 (DataVersion {dataVersion})";
        if (below == Known[^1]) return $"Posterior a {below.Name} (DataVersion {dataVersion}, no registrada todavía)";
        return $"Entre {below.Name} y la siguiente (DataVersion {dataVersion})";
    }
}
