using SchematicStudio.Core.Model;
using SchematicStudio.Core.Nbt;
using SchematicStudio.Core.Legacy;

namespace SchematicStudio.SchematicReader.Formats;

/// <summary>
/// Formato .schematic de MCEdit / WorldEdit 6 / Schematica (Minecraft ≤ 1.12.2).
/// Bloques como IDs numéricos (Blocks + AddBlocks) y metadatos de 4 bits (Data).
/// </summary>
public sealed class McEditSchematicReader : ISchematicFormatReader
{
    public string FormatName => "MCEdit";
    public IReadOnlyList<string> Extensions { get; } = [".schematic"];

    public bool CanRead(NbtDocument document) =>
        document.Root.TryGet<NbtByteArray>("Blocks", out _) && document.Root.TryGet<NbtByteArray>("Data", out _);

    public Schematic Read(NbtDocument document, ImportContext ctx)
    {
        var root = document.Root;
        var materials = root.TryGetString("Materials") ?? "Alpha";
        if (materials != "Alpha")
            throw new UnsupportedSchematicException($"Materiales '{materials}' no compatibles (solo 'Alpha', Java Edition).");

        int width = root.GetUnsignedShort("Width");
        int height = root.GetUnsignedShort("Height");
        int length = root.GetUnsignedShort("Length");
        var schem = new Schematic(width, height, length)
        {
            SourceFormat = SchematicFormat.McEdit,
            VersionHint = "1.12.2 o anterior (IDs numéricos legacy)",
        };

        var blocks = root.Get<NbtByteArray>("Blocks").Value;
        var data = root.Get<NbtByteArray>("Data").Value;
        byte[]? add = root.TryGet<NbtByteArray>("AddBlocks", out var a) ? a.Value : null;
        if (add is null && root.TryGet<NbtByteArray>("Add", out var a2)) add = a2.Value;
        if (blocks.Length < schem.Volume || data.Length < schem.Volume)
            throw new NbtFormatException($"Blocks/Data tienen {blocks.Length}/{data.Length} entradas; se esperaban {schem.Volume}.");

        if (root.Contains("SchematicaMapping") || root.Contains("BlockIDs"))
            ctx.Warn("El archivo incluye una tabla de IDs propia (mods). Se usan los IDs vanilla de 1.12.2.");

        var paletteCache = new Dictionary<int, int>();
        var unknown = new Dictionary<string, long>();
        int layer = width * length;
        for (int i = 0; i < schem.Volume; i++)
        {
            if (i % layer == 0)
            {
                ctx.ThrowIfCancelled();
                ctx.Report("Traduciendo IDs legacy", (double)i / schem.Volume);
            }
            int id = blocks[i] & 0xFF;
            if (add is not null && (i >> 1) < add.Length)
            {
                id |= (i & 1) == 0
                    ? (add[i >> 1] & 0x0F) << 8
                    : (add[i >> 1] & 0xF0) << 4;
            }
            int meta = data[i] & 0x0F;
            if (id == 0) continue; // aire: valor por defecto, no ocupa memoria
            int key = (id << 4) | meta;
            if (!paletteCache.TryGetValue(key, out var p))
            {
                var state = LegacyBlockMapping.Map(id, meta);
                if (state.Namespace == "schematicstudio") unknown[$"{id}:{meta}"] = 0;
                p = schem.AddToPalette(state);
                paletteCache[key] = p;
            }
            var pos = schem.PositionOf(i);
            schem.SetPaletteIndex(pos.X, pos.Y, pos.Z, p);
        }

        CombineTwoBlockHalves(schem);
        int shaped = LegacyShapes.Apply(schem);

        if (unknown.Count > 0)
            ctx.Warn($"IDs legacy sin correspondencia conocida: {string.Join(", ", unknown.Keys.Take(20))}{(unknown.Count > 20 ? "…" : "")}.");
        ctx.Warn("Formato legacy: se traducen orientaciones (escaleras, losas, troncos, puertas, camas, cofres, raíles, hornos, pistones…) y se calculan " +
                 $"a partir de los vecinos las conexiones de vallas, paneles, muros y redstone, la forma de las escaleras y los cofres dobles ({shaped:N0} bloques), " +
                 "como hace el juego. Algunos detalles que dependen del entorno (p. ej. muros altos) se aproximan.");

        // WorldEdit: WEOrigin = esquina mínima de la región en el mundo; WEOffset = esquina mínima − origen,
        // así que el punto de pegado en el mundo es WEOrigin − WEOffset.
        if (root.TryGetInt("WEOffsetX") is int ox && root.TryGetInt("WEOffsetY") is int oy && root.TryGetInt("WEOffsetZ") is int oz)
            schem.Origin = new Int3(-ox, -oy, -oz);
        if (root.TryGetInt("WEOriginX") is int gx && root.TryGetInt("WEOriginY") is int gy && root.TryGetInt("WEOriginZ") is int gz)
            schem.WorldOrigin = new Int3(gx, gy, gz) + schem.Origin;

        if (root.TryGet<NbtList>("TileEntities", out var tes))
        {
            foreach (var t in tes.OfTagType<NbtCompound>())
            {
                if (t.TryGetInt("x") is int x && t.TryGetInt("y") is int y && t.TryGetInt("z") is int z)
                    schem.BlockEntities.Add(new BlockEntityData(new Int3(x, y, z), t.TryGetString("id") ?? "desconocido", t));
            }
        }
        if (root.TryGet<NbtList>("Entities", out var ents))
        {
            foreach (var e in ents.OfTagType<NbtCompound>())
                schem.Entities.Add(new EntityData(NbtHelpers.TryReadDouble3(e["Pos"]) ?? default, e.TryGetString("id") ?? "desconocido", e));
            if (ents.Count > 0)
                ctx.Warn("Las entidades del formato legacy usan coordenadas absolutas del mundo original.");
        }

        return schem;
    }

    private static readonly HashSet<string> DoublePlants =
        ["minecraft:sunflower", "minecraft:lilac", "minecraft:tall_grass", "minecraft:large_fern", "minecraft:rose_bush", "minecraft:peony"];

    /// <summary>
    /// En 1.12 los bloques de dos alturas reparten sus datos entre ambas mitades: la mitad superior de una
    /// planta doble no guarda la especie, y en las puertas la orientación/abierta va abajo y la bisagra/energía
    /// arriba. En 1.13+ cada mitad lleva todo; si no coinciden, el juego elimina el bloque al colocarlo.
    /// (Error detectado al colocar en Minecraft 26.3 un .schematic convertido: los girasoles desaparecían.)
    /// </summary>
    private static void CombineTwoBlockHalves(Schematic s)
    {
        var palette = s.Palette;
        for (int y = 1; y < s.Height; y++)
        for (int z = 0; z < s.Length; z++)
        for (int x = 0; x < s.Width; x++)
        {
            var upper = palette[s.GetPaletteIndex(x, y, z)];
            if (upper.Properties.GetValueOrDefault("half") != "upper") continue;
            var lower = palette[s.GetPaletteIndex(x, y - 1, z)];
            if (lower.Properties.GetValueOrDefault("half") != "lower") continue;

            if (DoublePlants.Contains(upper.Name) && DoublePlants.Contains(lower.Name))
            {
                if (upper.Name != lower.Name) s.SetBlock(x, y, z, new BlockState(lower.Name, [new("half", "upper")]));
            }
            else if (upper.Name == lower.Name && upper.Name.EndsWith("_door"))
            {
                string P(BlockState st, string k, string d) => st.Properties.GetValueOrDefault(k, d);
                var facing = P(lower, "facing", "north");
                var open = P(lower, "open", "false");
                var hinge = P(upper, "hinge", "left");
                var powered = P(upper, "powered", "false");
                KeyValuePair<string, string>[] Props(string half) =>
                    [new("facing", facing), new("half", half), new("hinge", hinge), new("open", open), new("powered", powered)];
                s.SetBlock(x, y - 1, z, new BlockState(lower.Name, Props("lower")));
                s.SetBlock(x, y, z, new BlockState(upper.Name, Props("upper")));
            }
        }
    }
}
