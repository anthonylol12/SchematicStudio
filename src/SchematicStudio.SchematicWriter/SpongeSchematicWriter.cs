using SchematicStudio.Core.Model;
using SchematicStudio.Core.Nbt;

namespace SchematicStudio.SchematicWriter;

/// <summary>
/// Escritor de Sponge Schematic v2 (WorldEdit 7.0–7.2, FAWE) y v3 (WorldEdit 7.3+, FAWE).
/// Bloques como paleta de cadenas «nombre[propiedades]» + índices VarInt en orden Y → Z → X.
/// </summary>
public static class SpongeSchematicWriter
{
    public static NbtDocument Write(WriterInput input, int version)
    {
        if (version is not (2 or 3)) throw new ArgumentOutOfRangeException(nameof(version), "Solo se escriben las versiones 2 y 3.");
        var s = input.Schematic;
        WriterHelpers.CheckShortDimensions(s, ".schem");

        // Paleta del archivo: el aire siempre en el índice 0.
        var filePalette = new Dictionary<string, int>(StringComparer.Ordinal) { ["minecraft:air"] = 0 };
        var map = new int[s.Palette.Count];
        for (int i = 0; i < map.Length; i++)
        {
            var key = (input.Palette[i] ?? BlockState.Air).ToString();
            if (!filePalette.TryGetValue(key, out var idx)) filePalette[key] = idx = filePalette.Count;
            map[i] = idx;
        }

        using var data = new MemoryStream();
        for (int y = 0; y < s.Height; y++)
        for (int z = 0; z < s.Length; z++)
        for (int x = 0; x < s.Width; x++)
        {
            uint v = (uint)map[s.GetPaletteIndex(x, y, z)];
            while ((v & ~0x7Fu) != 0)
            {
                data.WriteByte((byte)((v & 0x7F) | 0x80));
                v >>= 7;
            }
            data.WriteByte((byte)v);
        }

        var paletteTag = new NbtCompound();
        foreach (var (name, idx) in filePalette) paletteTag[name] = new NbtInt(idx);

        var blockEntities = new NbtList(NbtTagType.Compound);
        foreach (var be in s.BlockEntities)
        {
            var clean = WriterHelpers.CleanBlockEntityData(be.Data);
            var tag = new NbtCompound
            {
                ["Pos"] = new NbtIntArray([be.Position.X, be.Position.Y, be.Position.Z]),
                ["Id"] = new NbtString(be.Id),
            };
            if (version >= 3) tag["Data"] = clean;
            else foreach (var (k, v) in clean) tag[k] = v;
            blockEntities.Add(tag);
        }

        var entities = new NbtList(NbtTagType.Compound);
        foreach (var e in s.Entities)
        {
            var clean = WriterHelpers.CleanEntityData(e.Data);
            var tag = new NbtCompound { ["Pos"] = WriterHelpers.DoubleList(e.Position), ["Id"] = new NbtString(e.Id) };
            if (version >= 3) tag["Data"] = clean;
            else foreach (var (k, v) in clean) tag[k] = v;
            entities.Add(tag);
        }

        // Origen (semántica de WorldEdit): ver Schematic.Origin / WorldOrigin.
        var minusOrigin = new Int3(-s.Origin.X, -s.Origin.Y, -s.Origin.Z);
        var metadata = new NbtCompound
        {
            ["Name"] = new NbtString(input.Name ?? s.Name ?? "Schematic Studio"),
            ["Author"] = new NbtString(input.Author ?? s.Author ?? "Schematic Studio"),
            ["Date"] = new NbtLong(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
        };

        var schem = new NbtCompound
        {
            ["Version"] = new NbtInt(version),
            ["DataVersion"] = new NbtInt(input.DataVersion),
            ["Width"] = new NbtShort(unchecked((short)s.Width)),
            ["Height"] = new NbtShort(unchecked((short)s.Height)),
            ["Length"] = new NbtShort(unchecked((short)s.Length)),
            ["Metadata"] = metadata,
        };
        if (version >= 3)
        {
            // v3: Offset = esquina mínima − origen; posición del origen en el mundo en Metadata.WorldEdit.Origin.
            schem["Offset"] = new NbtIntArray([minusOrigin.X, minusOrigin.Y, minusOrigin.Z]);
            if (WriterHelpers.WorldOriginFor(s, input.DataVersion) is { } wo)
                metadata["WorldEdit"] = new NbtCompound
                {
                    ["Origin"] = new NbtIntArray([wo.X, wo.Y, wo.Z]),
                    ["Version"] = new NbtString("Schematic Studio"),
                };
        }
        else
        {
            // v2: Offset = esquina mínima en el mundo; WEOffset = esquina mínima − origen.
            var min = (WriterHelpers.WorldOriginFor(s, input.DataVersion) ?? Int3.Zero) + minusOrigin;
            schem["Offset"] = new NbtIntArray([min.X, min.Y, min.Z]);
            metadata["WEOffsetX"] = new NbtInt(minusOrigin.X);
            metadata["WEOffsetY"] = new NbtInt(minusOrigin.Y);
            metadata["WEOffsetZ"] = new NbtInt(minusOrigin.Z);
        }

        if (version >= 3)
        {
            schem["Blocks"] = new NbtCompound
            {
                ["Palette"] = paletteTag,
                ["Data"] = new NbtByteArray(data.ToArray()),
                ["BlockEntities"] = blockEntities,
            };
            schem["Entities"] = entities;
            return new NbtDocument("", new NbtCompound { ["Schematic"] = schem });
        }

        schem["PaletteMax"] = new NbtInt(filePalette.Count);
        schem["Palette"] = paletteTag;
        schem["BlockData"] = new NbtByteArray(data.ToArray());
        schem["BlockEntities"] = blockEntities;
        schem["Entities"] = entities;
        return new NbtDocument("Schematic", schem);
    }
}
