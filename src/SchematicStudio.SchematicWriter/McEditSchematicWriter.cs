using SchematicStudio.Core.Nbt;

namespace SchematicStudio.SchematicWriter;

/// <summary>
/// Escritor del formato .schematic de MCEdit / WorldEdit 6 / Schematica (Minecraft ≤ 1.12.2).
/// Bloques como id (Blocks + AddBlocks para id &gt; 255) y metadatos de 4 bits (Data).
/// </summary>
public static class McEditSchematicWriter
{
    public static NbtDocument Write(WriterInput input)
    {
        var s = input.Schematic;
        var legacy = input.LegacyPalette ?? throw new InvalidOperationException("Falta la traducción a IDs legacy.");
        WriterHelpers.CheckShortDimensions(s, ".schematic");

        long volume = s.Volume;
        var blocks = new byte[volume];
        var data = new byte[volume];
        byte[]? add = legacy.Any(l => l.Id > 255) ? new byte[(volume + 1) / 2] : null;

        int i = 0;
        for (int y = 0; y < s.Height; y++)
        for (int z = 0; z < s.Length; z++)
        for (int x = 0; x < s.Width; x++, i++)
        {
            var l = legacy[s.GetPaletteIndex(x, y, z)];
            blocks[i] = (byte)(l.Id & 0xFF);
            data[i] = (byte)(l.Data & 0x0F);
            if (add is not null && l.Id > 255)
            {
                int hi = (l.Id >> 8) & 0x0F;
                // Igual que WorldEdit: índice par → nibble bajo, impar → nibble alto.
                add[i >> 1] |= (byte)((i & 1) == 0 ? hi : hi << 4);
            }
        }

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

        // WorldEdit (lector y escritor de MCEdit): WEOrigin = esquina MÍNIMA de la región en el mundo y
        // WEOffset = esquina mínima − origen. WorldEdit 6 recorta la región a Y 0–255: si la esquina queda fuera,
        // la construcción se pega aplastada en una capa. Sin posición en el mundo, la esquina es (0, 0, 0).
        var wo = WriterHelpers.WorldOriginFor(s, 0) is { } w ? w - s.Origin : new Core.Model.Int3(0, 0, 0); // .schematic = 1.12.2 o anterior
        var root = new NbtCompound
        {
            ["Width"] = new NbtShort(unchecked((short)s.Width)),
            ["Height"] = new NbtShort(unchecked((short)s.Height)),
            ["Length"] = new NbtShort(unchecked((short)s.Length)),
            ["Materials"] = new NbtString("Alpha"),
            ["Blocks"] = new NbtByteArray(blocks),
            ["Data"] = new NbtByteArray(data),
            ["Entities"] = entities,
            ["TileEntities"] = tileEntities,
            ["WEOriginX"] = new NbtInt(wo.X),
            ["WEOriginY"] = new NbtInt(wo.Y),
            ["WEOriginZ"] = new NbtInt(wo.Z),
            ["WEOffsetX"] = new NbtInt(-s.Origin.X),
            ["WEOffsetY"] = new NbtInt(-s.Origin.Y),
            ["WEOffsetZ"] = new NbtInt(-s.Origin.Z),
        };
        if (add is not null) root["AddBlocks"] = new NbtByteArray(add);
        return new NbtDocument("Schematic", root);
    }
}
