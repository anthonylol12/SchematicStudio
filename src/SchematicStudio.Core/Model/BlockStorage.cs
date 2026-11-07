namespace SchematicStudio.Core.Model;

/// <summary>
/// Almacenamiento disperso de índices de paleta en chunks de 16×16×16.
/// Un chunk que no se ha escrito no ocupa memoria y vale <see cref="DefaultIndex"/> en todas sus
/// posiciones. Las construcciones grandes suelen ser mayoritariamente aire, así que se ahorra
/// la mayor parte de la memoria que necesitaría un array denso.
/// Cada entrada ocupa 2 bytes (hasta 65.536 estados distintos).
/// </summary>
public sealed class BlockStorage
{
    public const int ChunkBits = 4;
    public const int ChunkSize = 1 << ChunkBits;
    public const int ChunkVolume = ChunkSize * ChunkSize * ChunkSize;
    private const int Mask = ChunkSize - 1;

    private readonly ushort[]?[] _chunks;

    public BlockStorage(int width, int height, int length, int defaultIndex = 0)
    {
        Width = width;
        Height = height;
        Length = length;
        ChunksX = (width + Mask) >> ChunkBits;
        ChunksY = (height + Mask) >> ChunkBits;
        ChunksZ = (length + Mask) >> ChunkBits;
        _chunks = new ushort[]?[(long)ChunksX * ChunksY * ChunksZ];
        DefaultIndex = defaultIndex;
    }

    public int Width { get; }
    public int Height { get; }
    public int Length { get; }
    public int ChunksX { get; }
    public int ChunksY { get; }
    public int ChunksZ { get; }

    /// <summary>Valor de las posiciones de chunks no asignados.</summary>
    public int DefaultIndex { get; set; }

    public int AllocatedChunks => _chunks.Count(c => c is not null);
    public long AllocatedBytes => (long)AllocatedChunks * ChunkVolume * sizeof(ushort);

    private int ChunkIndex(int cx, int cy, int cz) => (cy * ChunksZ + cz) * ChunksX + cx;
    private static int Local(int x, int y, int z) => ((y & Mask) << 8) | ((z & Mask) << 4) | (x & Mask);

    public int Get(int x, int y, int z)
    {
        var chunk = _chunks[ChunkIndex(x >> ChunkBits, y >> ChunkBits, z >> ChunkBits)];
        return chunk is null ? DefaultIndex : chunk[Local(x, y, z)];
    }

    public void Set(int x, int y, int z, int value)
    {
        if ((uint)value > ushort.MaxValue)
            throw new InvalidOperationException("La construcción supera 65.536 estados de bloque distintos.");
        int ci = ChunkIndex(x >> ChunkBits, y >> ChunkBits, z >> ChunkBits);
        var chunk = _chunks[ci];
        if (chunk is null)
        {
            if (value == DefaultIndex) return;
            chunk = new ushort[ChunkVolume];
            if (DefaultIndex != 0) Array.Fill(chunk, (ushort)DefaultIndex);
            _chunks[ci] = chunk;
        }
        chunk[Local(x, y, z)] = (ushort)value;
    }

    /// <summary>Copia con los índices traducidos mediante <paramref name="map"/> (índice antiguo → nuevo).</summary>
    public BlockStorage RemapCopy(int[] map)
    {
        var copy = new BlockStorage(Width, Height, Length, map[DefaultIndex]);
        for (int i = 0; i < _chunks.Length; i++)
        {
            var src = _chunks[i];
            if (src is null) continue;
            var dst = new ushort[ChunkVolume];
            for (int j = 0; j < dst.Length; j++) dst[j] = (ushort)map[src[j]];
            copy._chunks[i] = dst;
        }
        return copy;
    }

    /// <summary>Indica si el chunk (en coordenadas de chunk) no está asignado, es decir, es uniforme con el valor por defecto.</summary>
    public bool IsChunkEmpty(int cx, int cy, int cz) =>
        cx < 0 || cy < 0 || cz < 0 || cx >= ChunksX || cy >= ChunksY || cz >= ChunksZ || _chunks[ChunkIndex(cx, cy, cz)] is null;

    /// <summary>Cuenta cuántas posiciones (dentro de los límites) usan cada índice de paleta.</summary>
    public long[] CountUsage(int paletteSize, CancellationToken ct = default)
    {
        var counts = new long[Math.Max(paletteSize, DefaultIndex + 1)];
        long counted = 0;
        for (int cy = 0; cy < ChunksY; cy++)
        {
            ct.ThrowIfCancellationRequested();
            for (int cz = 0; cz < ChunksZ; cz++)
            for (int cx = 0; cx < ChunksX; cx++)
            {
                var chunk = _chunks[ChunkIndex(cx, cy, cz)];
                if (chunk is null) continue;
                int x0 = cx << ChunkBits, y0 = cy << ChunkBits, z0 = cz << ChunkBits;
                int x1 = Math.Min(x0 + ChunkSize, Width), y1 = Math.Min(y0 + ChunkSize, Height), z1 = Math.Min(z0 + ChunkSize, Length);
                for (int y = y0; y < y1; y++)
                for (int z = z0; z < z1; z++)
                for (int x = x0; x < x1; x++)
                {
                    counts[chunk[Local(x, y, z)]]++;
                    counted++;
                }
            }
        }
        counts[DefaultIndex] += (long)Width * Height * Length - counted;
        return counts;
    }

    /// <summary>Recorre las posiciones cuyo índice cumple la condición (solo chunks asignados, salvo que el valor por defecto cumpla).</summary>
    public IEnumerable<Int3> Find(Func<int, bool> predicate)
    {
        bool defaultMatches = predicate(DefaultIndex);
        for (int cy = 0; cy < ChunksY; cy++)
        for (int cz = 0; cz < ChunksZ; cz++)
        for (int cx = 0; cx < ChunksX; cx++)
        {
            var chunk = _chunks[ChunkIndex(cx, cy, cz)];
            if (chunk is null && !defaultMatches) continue;
            int x0 = cx << ChunkBits, y0 = cy << ChunkBits, z0 = cz << ChunkBits;
            int x1 = Math.Min(x0 + ChunkSize, Width), y1 = Math.Min(y0 + ChunkSize, Height), z1 = Math.Min(z0 + ChunkSize, Length);
            for (int y = y0; y < y1; y++)
            for (int z = z0; z < z1; z++)
            for (int x = x0; x < x1; x++)
            {
                int v = chunk is null ? DefaultIndex : chunk[Local(x, y, z)];
                if (predicate(v)) yield return new Int3(x, y, z);
            }
        }
    }
}
