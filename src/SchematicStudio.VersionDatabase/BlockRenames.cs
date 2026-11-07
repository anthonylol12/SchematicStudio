namespace SchematicStudio.VersionDatabase;

/// <summary>
/// Bloques que Mojang ha renombrado. Internamente Schematic Studio usa siempre el nombre más
/// reciente; al leer archivos antiguos se traducen y al exportar a versiones antiguas se
/// deshará la traducción (Fase 3).
/// Comprobado comparando los .jar oficiales: grass→short_grass desaparece en 1.20.3 y
/// chain→iron_chain en 1.21.9. grass_path→dirt_path es de 1.17 (20w45a).
/// </summary>
public static class BlockRenames
{
    public sealed record Rename(string OldName, string NewName, int SinceDataVersion, string SinceVersion);

    public static readonly IReadOnlyList<Rename> All =
    [
        new("minecraft:grass_path", "minecraft:dirt_path", 2724, "1.17"),
        new("minecraft:grass", "minecraft:short_grass", 3698, "1.20.3"),
        new("minecraft:chain", "minecraft:iron_chain", 4554, "1.21.9"),
    ];

    private static readonly Dictionary<string, string> OldToNew = All.ToDictionary(r => r.OldName, r => r.NewName);

    /// <summary>Traduce un nombre antiguo al nombre actual (o lo devuelve igual).</summary>
    public static string Normalize(string name) => OldToNew.GetValueOrDefault(name, name);

    /// <summary>Nombre que tenía el bloque en una versión concreta (para exportar).</summary>
    public static string NameInVersion(string currentName, int dataVersion)
    {
        foreach (var r in All)
            if (r.NewName == currentName && dataVersion > 0 && dataVersion < r.SinceDataVersion) return r.OldName;
        return currentName;
    }
}
