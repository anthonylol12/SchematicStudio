using SchematicStudio.Core.Nbt;

namespace SchematicStudio.Core.Model;

public enum SchematicFormat
{
    Unknown,
    SpongeV1,
    SpongeV2,
    SpongeV3,
    McEdit,
    Litematica,
    StructureNbt,
}

public static class SchematicFormatInfo
{
    public static string DisplayName(SchematicFormat f) => f switch
    {
        SchematicFormat.SpongeV1 => "Sponge Schematic v1 (.schem)",
        SchematicFormat.SpongeV2 => "Sponge Schematic v2 (.schem)",
        SchematicFormat.SpongeV3 => "Sponge Schematic v3 (.schem)",
        SchematicFormat.McEdit => "MCEdit / Schematica (.schematic)",
        SchematicFormat.Litematica => "Litematica (.litematic)",
        SchematicFormat.StructureNbt => "Estructura de Minecraft (.nbt)",
        _ => "Desconocido",
    };

    public static string Extension(SchematicFormat f) => f switch
    {
        SchematicFormat.SpongeV1 or SchematicFormat.SpongeV2 or SchematicFormat.SpongeV3 => ".schem",
        SchematicFormat.McEdit => ".schematic",
        SchematicFormat.Litematica => ".litematic",
        SchematicFormat.StructureNbt => ".nbt",
        _ => "",
    };
}

/// <summary>Entidad de bloque (cofres, carteles, etc.). La posición es relativa a la construcción.</summary>
public sealed record BlockEntityData(Int3 Position, string Id, NbtCompound Data);

/// <summary>Entidad (armaduras, cuadros, mobs...). La posición es relativa a la construcción.</summary>
public sealed record EntityData(Double3 Position, string Id, NbtCompound Data);

/// <summary>
/// Modelo interno común a todos los formatos: volumen de índices de paleta guardado en chunks
/// dispersos (<see cref="BlockStorage"/>). El índice lineal (<see cref="IndexOf"/>) sigue el
/// orden Y → Z → X, el mismo que Sponge y Litematica.
/// La entrada 0 de la paleta es siempre <c>minecraft:air</c>.
/// </summary>
public sealed class Schematic
{
    /// <summary>Volumen máximo admitido (2.000 millones de posiciones; solo ocupan memoria los chunks con bloques).</summary>
    public const long MaxVolume = int.MaxValue;

    private readonly List<BlockState> _palette = new();
    private readonly Dictionary<BlockState, int> _paletteLookup = new();

    public Schematic(int width, int height, int length)
    {
        if (width <= 0 || height <= 0 || length <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), $"Dimensiones no válidas: {width}x{height}x{length}.");
        long volume = (long)width * height * length;
        if (volume > MaxVolume)
            throw new InvalidOperationException($"La construcción es demasiado grande ({volume:N0} posiciones; máximo {MaxVolume:N0}).");

        Width = width;
        Height = height;
        Length = length;
        Volume = volume;
        Blocks = new BlockStorage(width, height, length);
        AddToPalette(BlockState.Air);
    }

    /// <summary>Tamaño en X.</summary>
    public int Width { get; }
    /// <summary>Tamaño en Y.</summary>
    public int Height { get; }
    /// <summary>Tamaño en Z.</summary>
    public int Length { get; }
    public long Volume { get; }

    /// <summary>Índices de paleta por posición.</summary>
    public BlockStorage Blocks { get; private set; }

    public IReadOnlyList<BlockState> Palette => _palette;

    /// <summary>
    /// Origen o punto de pegado, relativo a la esquina mínima de la construcción (en sus coordenadas).
    /// Es el punto que WorldEdit coloca en la posición del jugador al pegar, y el origen de las regiones de Litematica.
    /// Cada formato lo guarda a su manera: Sponge v3 «Offset» = −Origin; Sponge v2 y .schematic «WEOffset» = −Origin;
    /// Litematica «Position» de la región = −Origin. Las estructuras .nbt no lo guardan (equivale a 0,0,0).
    /// </summary>
    public Int3 Origin { get; set; }

    /// <summary>
    /// Posición en el mundo del origen cuando se copió (anclaje), si el formato la guarda: Sponge v3
    /// «Metadata.WorldEdit.Origin», Sponge v2 «Offset» + origen, .schematic «WEOrigin». La usa «//paste -o».
    /// </summary>
    public Int3? WorldOrigin { get; set; }

    /// <summary>DataVersion de Minecraft. 0 si el formato no la almacena.</summary>
    public int DataVersion { get; set; }

    /// <summary>Indicación textual de versión cuando no hay DataVersion (p. ej. formato legacy).</summary>
    public string? VersionHint { get; set; }

    public SchematicFormat SourceFormat { get; set; }
    public string? SourcePath { get; set; }
    public string? Name { get; set; }
    public string? Author { get; set; }

    public List<BlockEntityData> BlockEntities { get; } = new();
    public List<EntityData> Entities { get; } = new();

    /// <summary>Información del archivo original que no se ha podido incorporar al modelo.</summary>
    public List<string> Warnings { get; } = new();

    public bool Contains(int x, int y, int z) =>
        x >= 0 && y >= 0 && z >= 0 && x < Width && y < Height && z < Length;

    public int IndexOf(int x, int y, int z) => (y * Length + z) * Width + x;

    public Int3 PositionOf(int index)
    {
        int x = index % Width;
        int rest = index / Width;
        int z = rest % Length;
        int y = rest / Length;
        return new Int3(x, y, z);
    }

    public int GetPaletteIndex(int x, int y, int z) => Blocks.Get(x, y, z);

    /// <summary>Escribe un índice de paleta ya existente (uso interno de los lectores; sin comprobación de límites).</summary>
    public void SetPaletteIndex(int x, int y, int z, int paletteIndex) => Blocks.Set(x, y, z, paletteIndex);

    public BlockState GetBlock(int x, int y, int z) => _palette[Blocks.Get(x, y, z)];

    public void SetBlock(int x, int y, int z, BlockState state)
    {
        if (!Contains(x, y, z)) throw new ArgumentOutOfRangeException(nameof(x), $"({x}, {y}, {z}) está fuera de la construcción.");
        Blocks.Set(x, y, z, AddToPalette(state));
    }

    /// <summary>Devuelve el índice de paleta del estado, añadiéndolo si no existe.</summary>
    public int AddToPalette(BlockState state)
    {
        if (_paletteLookup.TryGetValue(state, out var index)) return index;
        index = _palette.Count;
        _palette.Add(state);
        _paletteLookup[state] = index;
        return index;
    }

    /// <summary>
    /// Crea una copia en la que cada entrada de la paleta original se sustituye por
    /// <paramref name="replacements"/>[i]. Conserva dimensiones, offsets, entidades y metadatos.
    /// </summary>
    public Schematic WithPalette(IReadOnlyList<BlockState> replacements)
    {
        if (replacements.Count != _palette.Count)
            throw new ArgumentException("Debe haber un reemplazo por cada entrada de la paleta.", nameof(replacements));
        var result = new Schematic(Width, Height, Length, null!);
        var map = new int[_palette.Count];
        for (int i = 0; i < map.Length; i++) map[i] = result.AddToPalette(replacements[i]);
        result.Blocks = Blocks.RemapCopy(map);
        result.Origin = Origin;
        result.WorldOrigin = WorldOrigin;
        result.DataVersion = DataVersion;
        result.VersionHint = VersionHint;
        result.SourceFormat = SourceFormat;
        result.SourcePath = SourcePath;
        result.Name = Name;
        result.Author = Author;
        result.BlockEntities.AddRange(BlockEntities);
        result.Entities.AddRange(Entities);
        return result;
    }

    // Constructor para WithPalette: no reserva almacenamiento (se asigna después).
    private Schematic(int width, int height, int length, BlockStorage blocks)
    {
        Width = width;
        Height = height;
        Length = length;
        Volume = (long)width * height * length;
        Blocks = blocks;
        AddToPalette(BlockState.Air);
    }

    public BlockEntityData? GetBlockEntity(Int3 pos) => BlockEntities.FirstOrDefault(b => b.Position == pos);
}
