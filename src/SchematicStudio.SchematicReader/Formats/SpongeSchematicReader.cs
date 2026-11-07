using SchematicStudio.Core.Model;
using SchematicStudio.Core.Nbt;

namespace SchematicStudio.SchematicReader.Formats;

/// <summary>
/// Sponge Schematic Specification v1, v2 y v3 (WorldEdit 7+, FAWE).
/// v1/v2: la raíz contiene Palette + BlockData. v3: la raíz contiene un compuesto "Schematic"
/// con Blocks{Palette, Data, BlockEntities}.
/// </summary>
public sealed class SpongeSchematicReader : ISchematicFormatReader
{
    public string FormatName => "Sponge";
    public IReadOnlyList<string> Extensions { get; } = [".schem"];

    public bool CanRead(NbtDocument document)
    {
        var root = document.Root;
        if (root.TryGet<NbtCompound>("Schematic", out var inner) && inner.Contains("Version")) return true;
        return root.Contains("Version") && root.TryGet<NbtByteArray>("BlockData", out _) && root.TryGet<NbtCompound>("Palette", out _);
    }

    public Schematic Read(NbtDocument document, ImportContext ctx)
    {
        var s = document.Root.TryGet<NbtCompound>("Schematic", out var inner) ? inner : document.Root;
        int version = s.GetInt("Version");
        if (version < 1) throw new NbtFormatException($"Versión de Sponge no válida ({version}).");
        if (version > 3) ctx.Warn($"Sponge Schematic v{version} no es conocida; se lee como v3.");

        int width = s.GetUnsignedShort("Width");
        int height = s.GetUnsignedShort("Height");
        int length = s.GetUnsignedShort("Length");
        var schem = new Schematic(width, height, length)
        {
            SourceFormat = version switch { 1 => SchematicFormat.SpongeV1, 2 => SchematicFormat.SpongeV2, _ => SchematicFormat.SpongeV3 },
            DataVersion = s.TryGetInt("DataVersion") ?? 0,
        };
        if (version == 1) schem.VersionHint = "1.13 o posterior (Sponge v1 no guarda DataVersion)";

        NbtCompound? palette;
        byte[]? data;
        NbtList? blockEntities;
        if (version >= 3)
        {
            if (s.TryGet<NbtCompound>("Blocks", out var blocks))
            {
                palette = blocks.Get<NbtCompound>("Palette");
                data = blocks.Get<NbtByteArray>("Data").Value;
                blockEntities = blocks.TryGet<NbtList>("BlockEntities", out var be) ? be : null;
            }
            else
            {
                palette = null; data = null; blockEntities = null;
                ctx.Warn("El archivo no contiene bloques (solo aire).");
            }
        }
        else
        {
            palette = s.Get<NbtCompound>("Palette");
            data = s.Get<NbtByteArray>("BlockData").Value;
            blockEntities = s.TryGet<NbtList>("BlockEntities", out var be) ? be
                : s.TryGet<NbtList>("TileEntities", out var te) ? te : null;
        }

        if (palette is not null && data is not null)
            DecodeBlocks(schem, palette, data, ctx);

        var offset = s.TryGet<NbtIntArray>("Offset", out var off) && off.Value.Length >= 3
            ? new Int3(off.Value[0], off.Value[1], off.Value[2]) : Int3.Zero;
        Int3? weOffset = null;
        Int3? weOrigin = null;
        if (s.TryGet<NbtCompound>("Metadata", out var meta))
        {
            schem.Name = meta.TryGetString("Name");
            schem.Author = meta.TryGetString("Author");
            if (meta.TryGetInt("WEOffsetX") is int ox && meta.TryGetInt("WEOffsetY") is int oy && meta.TryGetInt("WEOffsetZ") is int oz)
                weOffset = new Int3(ox, oy, oz);
            if (meta.TryGet<NbtCompound>("WorldEdit", out var we) && we.TryGet<NbtIntArray>("Origin", out var wo) && wo.Value.Length >= 3)
                weOrigin = new Int3(wo.Value[0], wo.Value[1], wo.Value[2]);
        }

        // Semántica de WorldEdit (lectores oficiales de Sponge):
        // v3: «Offset» = esquina mínima − origen; posición del origen en el mundo en Metadata.WorldEdit.Origin.
        // v1/v2: «Offset» = esquina mínima en el mundo; Metadata.WEOffset = esquina mínima − origen (si falta, origen = esquina mínima).
        if (version >= 3)
        {
            schem.Origin = new Int3(-offset.X, -offset.Y, -offset.Z);
            schem.WorldOrigin = weOrigin;
        }
        else
        {
            var we = weOffset ?? Int3.Zero;
            schem.Origin = new Int3(-we.X, -we.Y, -we.Z);
            schem.WorldOrigin = offset - we;
        }

        if (blockEntities is not null) ReadBlockEntities(schem, blockEntities, version, ctx);
        if (s.TryGet<NbtList>("Entities", out var entities)) ReadEntities(schem, entities, version);

        if (s.Contains("Biomes") || s.Contains("BiomeData"))
            ctx.Warn("El archivo contiene biomas: se ignoran en esta versión (pendiente).");

        return schem;
    }

    private static void DecodeBlocks(Schematic schem, NbtCompound palette, byte[] data, ImportContext ctx)
    {
        int max = 0;
        foreach (var (_, tag) in palette)
        {
            if (!NbtTag.TryGetInteger(tag, out var v) || v < 0) throw new NbtFormatException("Índice de paleta no válido.");
            max = Math.Max(max, (int)v);
        }
        var map = new int[max + 1];
        Array.Fill(map, -1);
        foreach (var (name, tag) in palette)
        {
            NbtTag.TryGetInteger(tag, out var v);
            map[(int)v] = schem.AddToPalette(BlockState.Parse(name));
        }

        int pos = 0;
        long read = 0;
        for (int y = 0; y < schem.Height; y++)
        {
            ctx.ThrowIfCancelled();
            ctx.Report("Decodificando bloques", (double)y / schem.Height);
            for (int z = 0; z < schem.Length; z++)
            for (int x = 0; x < schem.Width; x++, read++)
            {
                // VarInt: 7 bits por byte, el bit alto indica continuación.
                int value = 0, shift = 0;
                while (true)
                {
                    if (pos >= data.Length) throw new NbtFormatException($"BlockData truncado: se esperaban {schem.Volume} bloques, se leyeron {read}.");
                    byte b = data[pos++];
                    value |= (b & 0x7F) << shift;
                    if ((b & 0x80) == 0) break;
                    shift += 7;
                    if (shift > 28) throw new NbtFormatException("VarInt demasiado largo en BlockData.");
                }
                if (value >= map.Length || map[value] < 0)
                    throw new NbtFormatException($"BlockData referencia el índice {value}, que no existe en la paleta.");
                int target = map[value];
                if (target != 0) schem.SetPaletteIndex(x, y, z, target);
            }
        }
        if (pos != data.Length) ctx.Warn($"BlockData contiene {data.Length - pos} bytes sobrantes que se han ignorado.");
    }

    private static void ReadBlockEntities(Schematic schem, NbtList list, int version, ImportContext ctx)
    {
        foreach (var tag in list)
        {
            if (tag is not NbtCompound c) continue;
            try
            {
                var pos = NbtHelpers.ReadInt3(c["Pos"], "Pos");
                var id = c.TryGetString("Id") ?? c.TryGetString("id") ?? "desconocido";
                var data = version >= 3 && c.TryGet<NbtCompound>("Data", out var d) ? d : NbtHelpers.CopyWithout(c, "Pos", "Id");
                schem.BlockEntities.Add(new BlockEntityData(pos, id, data));
            }
            catch (NbtFormatException ex)
            {
                ctx.Warn($"Entidad de bloque ignorada: {ex.Message}");
            }
        }
    }

    private static void ReadEntities(Schematic schem, NbtList list, int version)
    {
        foreach (var tag in list)
        {
            if (tag is not NbtCompound c) continue;
            var pos = NbtHelpers.TryReadDouble3(c["Pos"]) ?? default;
            var id = c.TryGetString("Id") ?? c.TryGetString("id") ?? "desconocido";
            var data = version >= 3 && c.TryGet<NbtCompound>("Data", out var d) ? d : NbtHelpers.CopyWithout(c, "Pos", "Id");
            schem.Entities.Add(new EntityData(pos, id, data));
        }
    }
}
