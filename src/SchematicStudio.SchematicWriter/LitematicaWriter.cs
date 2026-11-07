using SchematicStudio.Core.Model;
using SchematicStudio.Core.Nbt;

namespace SchematicStudio.SchematicWriter;

/// <summary>
/// Escritor de .litematic (una región). Paleta con el aire en el índice 0 y estados empaquetados
/// de forma continua en un array de longs (max(2, ⌈log₂ paleta⌉) bits por entrada).
/// </summary>
public static class LitematicaWriter
{
    /// <summary>
    /// Versión del formato Litematica que se escribe: 6 para 1.20.5+ (componentes de objetos), 5 para el resto.
    /// Litematica lee versiones anteriores a la suya y actualiza los datos con el DataFixer del juego.
    /// </summary>
    public static int FormatVersionFor(int dataVersion) => dataVersion >= 3837 ? 6 : 5;

    public static NbtDocument Write(WriterInput input)
    {
        var s = input.Schematic;

        var palette = new List<BlockState> { BlockState.Air };
        var paletteIndex = new Dictionary<BlockState, int> { [BlockState.Air] = 0 };
        var map = new int[s.Palette.Count];
        for (int i = 0; i < map.Length; i++)
        {
            var state = input.Palette[i] ?? BlockState.Air;
            if (!paletteIndex.TryGetValue(state, out var idx))
            {
                idx = palette.Count;
                palette.Add(state);
                paletteIndex[state] = idx;
            }
            map[i] = idx;
        }

        int bits = PackedLongArray.LitematicaBits(palette.Count);
        ulong mask = (1UL << bits) - 1;
        var packed = new long[(s.Volume * bits + 63) / 64];
        long index = 0, nonAir = 0;
        for (int y = 0; y < s.Height; y++)
        for (int z = 0; z < s.Length; z++)
        for (int x = 0; x < s.Width; x++, index++)
        {
            ulong v = (ulong)map[s.GetPaletteIndex(x, y, z)];
            if (v == 0) continue; // el array empieza a cero
            nonAir++;
            long startOffset = index * bits;
            int startArr = (int)(startOffset >> 6);
            int endArr = (int)(((index + 1) * bits - 1) >> 6);
            int startBit = (int)(startOffset & 63);
            packed[startArr] = (long)((ulong)packed[startArr] | (v & mask) << startBit);
            if (startArr != endArr)
                packed[endArr] = (long)((ulong)packed[endArr] | (v & mask) >> (64 - startBit));
        }

        var paletteTag = new NbtList(NbtTagType.Compound);
        foreach (var st in palette) paletteTag.Add(WriterHelpers.PaletteEntry(st, input.DataVersion));

        var tileEntities = new NbtList(NbtTagType.Compound);
        foreach (var be in s.BlockEntities)
        {
            var tag = WriterHelpers.CleanBlockEntityData(be.Data);
            tag["id"] = new NbtString(be.Id);
            tag["x"] = new NbtInt(be.Position.X);
            tag["y"] = new NbtInt(be.Position.Y);
            tag["z"] = new NbtInt(be.Position.Z);
            tileEntities.Add(tag);
        }

        var entities = new NbtList(NbtTagType.Compound);
        foreach (var e in s.Entities)
        {
            var tag = WriterHelpers.CleanEntityData(e.Data);
            tag["id"] = new NbtString(e.Id);
            tag["Pos"] = WriterHelpers.DoubleList(e.Position);
            entities.Add(tag);
        }

        var name = input.Name ?? s.Name ?? "Schematic Studio";
        var region = new NbtCompound
        {
            ["Position"] = WriterHelpers.XYZ(-s.Origin.X, -s.Origin.Y, -s.Origin.Z), // relativa al origen
            ["Size"] = WriterHelpers.XYZ(s.Width, s.Height, s.Length),
            ["BlockStatePalette"] = paletteTag,
            ["BlockStates"] = new NbtLongArray(packed),
            ["TileEntities"] = tileEntities,
            ["Entities"] = entities,
            ["PendingBlockTicks"] = new NbtList(NbtTagType.Compound),
            ["PendingFluidTicks"] = new NbtList(NbtTagType.Compound),
        };

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var metadata = new NbtCompound
        {
            ["Name"] = new NbtString(name),
            ["Author"] = new NbtString(input.Author ?? s.Author ?? "Schematic Studio"),
            ["Description"] = new NbtString("Exportado con Schematic Studio"),
            ["RegionCount"] = new NbtInt(1),
            ["TotalBlocks"] = new NbtInt((int)Math.Min(int.MaxValue, nonAir)),
            ["TotalVolume"] = new NbtInt((int)Math.Min(int.MaxValue, s.Volume)),
            ["TimeCreated"] = new NbtLong(now),
            ["TimeModified"] = new NbtLong(now),
            ["EnclosingSize"] = WriterHelpers.XYZ(s.Width, s.Height, s.Length),
        };

        var root = new NbtCompound
        {
            ["MinecraftDataVersion"] = new NbtInt(input.DataVersion),
            ["Version"] = new NbtInt(FormatVersionFor(input.DataVersion)),
            ["Metadata"] = metadata,
            ["Regions"] = new NbtCompound { [name] = region },
        };
        return new NbtDocument("", root);
    }
}
