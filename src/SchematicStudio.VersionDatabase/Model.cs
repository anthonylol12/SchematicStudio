namespace SchematicStudio.VersionDatabase;

/// <summary>Una versión de Minecraft y los bloques que existen en ella (con nombres normalizados a la versión más reciente).</summary>
public sealed class GameVersion
{
    public required string Id { get; init; }

    /// <summary>DataVersion oficial; 0 si la versión es anterior a que existiera (1.8.x).</summary>
    public required int DataVersion { get; init; }

    /// <summary>Versión anterior al «aplanamiento» de 1.13 (IDs numéricos).</summary>
    public required bool IsLegacy { get; init; }

    /// <summary>Origen de los datos: ruta del .jar o «tabla legacy».</summary>
    public required string Source { get; init; }

    public required HashSet<string> Blocks { get; init; }

    public bool Contains(string blockName) => Blocks.Contains(blockName);

    public override string ToString() => Id;
}

/// <summary>Apariencia medida a partir de la textura real del bloque.</summary>
public sealed record BlockVisual(
    string Name,
    byte R, byte G, byte B,
    /// <summary>Desviación típica de la luminancia (0–255): cuánto «ruido» o detalle tiene la textura.</summary>
    float Contrast,
    /// <summary>Fracción de píxeles opacos de la textura (1 = totalmente opaco).</summary>
    float Coverage,
    string Texture,
    bool Tinted)
{
    public uint Rgb => ((uint)R << 16) | ((uint)G << 8) | B;
    public string Hex => $"#{R:X2}{G:X2}{B:X2}";
}
