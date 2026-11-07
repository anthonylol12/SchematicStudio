using SchematicStudio.Core.Model;
using SchematicStudio.Core.Nbt;

namespace SchematicStudio.SchematicWriter;

/// <summary>
/// Escritor de estructuras de Minecraft (.nbt) para el bloque de estructuras, /place template y jigsaw.
/// Cada bloque es una entrada {state, pos[, nbt]}; las posiciones vacías (structure_void) no se escriben.
/// </summary>
public static class StructureNbtWriter
{
    /// <summary>Tamaño máximo por eje que acepta el bloque de estructuras en el juego.</summary>
    public const int StructureBlockLimit = 48;

    public static NbtDocument Write(WriterInput input)
    {
        var s = input.Schematic;
        var palette = new List<BlockState>();
        var paletteIndex = new Dictionary<BlockState, int>();
        var map = new int[s.Palette.Count];
        for (int i = 0; i < map.Length; i++)
        {
            var state = input.Palette[i];
            bool skip = state is null || state.Name == "minecraft:structure_void" || state.IsAir && !input.IncludeAir;
            if (skip) { map[i] = -1; continue; }
            if (!paletteIndex.TryGetValue(state!, out var idx))
            {
                idx = palette.Count;
                palette.Add(state!);
                paletteIndex[state!] = idx;
            }
            map[i] = idx;
        }

        var blockEntities = s.BlockEntities.ToDictionary(b => b.Position, b => b);
        var blocks = new NbtList(NbtTagType.Compound);
        for (int y = 0; y < s.Height; y++)
        for (int z = 0; z < s.Length; z++)
        for (int x = 0; x < s.Width; x++)
        {
            int idx = map[s.GetPaletteIndex(x, y, z)];
            if (idx < 0) continue;
            var block = new NbtCompound { ["pos"] = WriterHelpers.IntList(x, y, z), ["state"] = new NbtInt(idx) };
            if (blockEntities.TryGetValue(new Int3(x, y, z), out var be))
            {
                var nbt = WriterHelpers.CleanBlockEntityData(be.Data);
                nbt["id"] = new NbtString(be.Id);
                block["nbt"] = nbt;
            }
            blocks.Add(block);
        }

        var paletteTag = new NbtList(NbtTagType.Compound);
        foreach (var st in palette) paletteTag.Add(WriterHelpers.PaletteEntry(st, input.DataVersion));

        var entities = new NbtList(NbtTagType.Compound);
        foreach (var e in s.Entities)
        {
            var nbt = WriterHelpers.CleanEntityData(e.Data);
            nbt["id"] = new NbtString(e.Id);
            nbt["Pos"] = WriterHelpers.DoubleList(e.Position);
            entities.Add(new NbtCompound
            {
                ["pos"] = WriterHelpers.DoubleList(e.Position),
                ["blockPos"] = WriterHelpers.IntList((int)Math.Floor(e.Position.X), (int)Math.Floor(e.Position.Y), (int)Math.Floor(e.Position.Z)),
                ["nbt"] = nbt,
            });
        }

        var root = new NbtCompound
        {
            ["DataVersion"] = new NbtInt(input.DataVersion),
            ["size"] = WriterHelpers.IntList(s.Width, s.Height, s.Length),
            ["palette"] = paletteTag,
            ["blocks"] = blocks,
            ["entities"] = entities,
        };
        return new NbtDocument("", root);
    }
}
