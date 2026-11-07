using System.Buffers.Binary;
using SchematicStudio.Core.Model;
using SchematicStudio.Core.Nbt;

/// <summary>
/// Lector mínimo de mundos Anvil (formato de chunks de 1.18+): permite consultar el estado de bloque
/// que el propio juego ha guardado en disco. Se usa para verificar exportaciones colocadas en el juego.
/// </summary>
internal sealed class AnvilWorld(string regionFolder)
{
    private readonly Dictionary<(int, int), NbtCompound?> _chunks = new();
    private readonly Dictionary<(int, int), byte[]?> _regions = new();

    public int ChunksRead => _chunks.Count(c => c.Value is not null);

    /// <summary>Id y data de un mundo 1.12 o anterior (secciones con Blocks/Data/Add); null si el chunk no existe o no es legacy.</summary>
    public (int Id, int Data)? GetLegacy(int x, int y, int z)
    {
        var chunk = Chunk(x >> 4, z >> 4);
        if (chunk is null || !chunk.TryGet<NbtCompound>("Level", out var level) || !level.TryGet<NbtList>("Sections", out var sections)) return null;
        foreach (var s in sections.OfTagType<NbtCompound>())
        {
            if (s.TryGetInt("Y") != (y >> 4) || !s.TryGet<NbtByteArray>("Blocks", out var blocks)) continue;
            int i = ((y & 15) << 8) | ((z & 15) << 4) | (x & 15);
            int id = blocks.Value[i] & 0xFF;
            if (s.TryGet<NbtByteArray>("Add", out var add)) id |= ((i & 1) == 0 ? add.Value[i >> 1] & 0x0F : (add.Value[i >> 1] >> 4) & 0x0F) << 8;
            int data = s.TryGet<NbtByteArray>("Data", out var d) ? ((i & 1) == 0 ? d.Value[i >> 1] & 0x0F : (d.Value[i >> 1] >> 4) & 0x0F) : 0;
            return (id, data);
        }
        return (0, 0);
    }

    public BlockState? GetBlock(int x, int y, int z)
    {
        var chunk = Chunk(x >> 4, z >> 4);
        if (chunk is not null && chunk.Contains("Level") && GetLegacy(x, y, z) is { } legacy)
            return SchematicStudio.Core.Legacy.LegacyBlockMapping.Map(legacy.Id, legacy.Data);
        if (chunk is null || !chunk.TryGet<NbtList>("sections", out var sections)) return null;
        int sy = y >> 4;
        foreach (var s in sections.OfTagType<NbtCompound>())
        {
            if (s.TryGetInt("Y") != sy) continue;
            if (!s.TryGet<NbtCompound>("block_states", out var bs)) return BlockState.Air;
            var palette = bs.Get<NbtList>("palette");
            int index = 0;
            if (palette.Count > 1 && bs.TryGet<NbtLongArray>("data", out var data))
            {
                int bits = Math.Max(4, 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)(palette.Count - 1)));
                int perLong = 64 / bits;
                int i = ((y & 15) << 8) | ((z & 15) << 4) | (x & 15);
                long word = data.Value[i / perLong];
                index = (int)((ulong)word >> (i % perLong * bits) & ((1UL << bits) - 1));
            }
            // 26.x guarda la paleta de los chunks como cadenas «nombre[propiedades]»; antes, como {Name, Properties}.
            if (palette[index] is NbtString text) return BlockState.Parse(text.Value);
            var entry = (NbtCompound)palette[index];
            // Lista heterogénea: los textos van envueltos en un compuesto con clave vacía {"": "minecraft:dirt"}.
            if (entry.TryGetString("") is { } wrapped) return BlockState.Parse(wrapped);
            var name = entry.TryGetString("Name") ?? entry.TryGetString("id")!;
            if (!entry.TryGet<NbtCompound>("Properties", out var props) && !entry.TryGet<NbtCompound>("properties", out props)) return new BlockState(name);
            return new BlockState(name, props.Select(p => new KeyValuePair<string, string>(p.Key, ((NbtString)p.Value).Value)));
        }
        return BlockState.Air;
    }

    public int BlockEntityCount(int cx, int cz) =>
        Chunk(cx, cz) is { } c && c.TryGet<NbtList>("block_entities", out var l) ? l.Count : 0;

    private NbtCompound? Chunk(int cx, int cz)
    {
        if (_chunks.TryGetValue((cx, cz), out var cached)) return cached;
        NbtCompound? result = null;
        int rx = cx >> 5, rz = cz >> 5;
        if (!_regions.TryGetValue((rx, rz), out var region))
        {
            var path = Path.Combine(regionFolder, $"r.{rx}.{rz}.mca");
            region = File.Exists(path) ? File.ReadAllBytes(path) : null;
            _regions[(rx, rz)] = region;
        }
        if (region is not null)
        {
            int idx = ((cx & 31) + (cz & 31) * 32) * 4;
            int offset = (region[idx] << 16 | region[idx + 1] << 8 | region[idx + 2]) * 4096;
            if (offset > 0)
            {
                int length = BinaryPrimitives.ReadInt32BigEndian(region.AsSpan(offset));
                byte compression = region[offset + 4];
                if (compression is 1 or 2 or 3)
                    result = NbtSerializer.Read(new MemoryStream(region, offset + 5, length - 1)).Root;
                else
                    throw new NotSupportedException($"Compresión de chunk {compression} no soportada en esta herramienta.");
            }
        }
        _chunks[(cx, cz)] = result;
        return result;
    }
}
