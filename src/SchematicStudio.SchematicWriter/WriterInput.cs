using SchematicStudio.Core.Legacy;
using SchematicStudio.Core.Model;
using SchematicStudio.Core.Nbt;

namespace SchematicStudio.SchematicWriter;

/// <summary>
/// Datos ya preparados para escribir: la construcción y, por cada índice de su paleta, el estado
/// exacto que debe aparecer en el archivo (con el nombre propio de la versión de destino).
/// La preparación (conversión de versión, nombres antiguos, bloques no válidos) la hace FormatConverter.
/// </summary>
public sealed class WriterInput
{
    public required Schematic Schematic { get; init; }

    /// <summary>Estado a escribir por índice de paleta de <see cref="Schematic"/>; <c>null</c> = posición vacía.</summary>
    public required IReadOnlyList<BlockState?> Palette { get; init; }

    /// <summary>Solo para .schematic: id:data legacy por índice de paleta.</summary>
    public IReadOnlyList<LegacyBlockReverseMapping.LegacyId>? LegacyPalette { get; init; }

    public required int DataVersion { get; init; }
    public string? Name { get; init; }
    public string? Author { get; init; }

    /// <summary>Solo para .nbt: escribir también las posiciones de aire (como hace el bloque de estructuras).</summary>
    public bool IncludeAir { get; init; } = true;
}

internal static class WriterHelpers
{
    private static readonly string[] PositionKeys = ["x", "y", "z", "id", "Id", "Pos"];

    /// <summary>Datos de la entidad de bloque sin las claves de posición/identificador (cada formato las escribe a su manera).</summary>
    public static NbtCompound CleanBlockEntityData(NbtCompound data)
    {
        var copy = new NbtCompound();
        foreach (var (k, v) in data)
            if (!PositionKeys.Contains(k, StringComparer.Ordinal)) copy[k] = v;
        return copy;
    }

    public static NbtCompound CleanEntityData(NbtCompound data)
    {
        var copy = new NbtCompound();
        foreach (var (k, v) in data)
            if (k is not ("Pos" or "Id" or "id")) copy[k] = v;
        return copy;
    }

    public static NbtList DoubleList(Double3 p) =>
        new(NbtTagType.Double, [new NbtDouble(p.X), new NbtDouble(p.Y), new NbtDouble(p.Z)]);

    public static NbtList IntList(int x, int y, int z) =>
        new(NbtTagType.Int, [new NbtInt(x), new NbtInt(y), new NbtInt(z)]);

    public static NbtCompound XYZ(int x, int y, int z) => new() { ["x"] = new NbtInt(x), ["y"] = new NbtInt(y), ["z"] = new NbtInt(z) };

    /// <summary>
    /// Estado como compuesto (Litematica y estructuras): {Name, Properties} hasta 26.2 y
    /// {id, properties} desde 26.3, según el DataVersion que se escribe.
    /// </summary>
    public static NbtCompound PaletteEntry(BlockState state, int dataVersion)
    {
        bool idKeys = Core.Versions.FormatChanges.BlockStateUsesIdKeys(dataVersion);
        var c = new NbtCompound { [idKeys ? "id" : "Name"] = new NbtString(state.Name) };
        if (state.Properties.Count > 0)
        {
            var props = new NbtCompound();
            foreach (var (k, v) in state.Properties) props[k] = new NbtString(v);
            c[idKeys ? "properties" : "Properties"] = props;
        }
        return c;
    }

    public static void CheckShortDimensions(Schematic s, string format)
    {
        if (s.Width > ushort.MaxValue || s.Height > ushort.MaxValue || s.Length > ushort.MaxValue)
            throw new InvalidOperationException($"{format} no admite dimensiones mayores de 65535.");
    }
}
