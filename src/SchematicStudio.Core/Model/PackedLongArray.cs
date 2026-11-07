namespace SchematicStudio.Core.Model;

/// <summary>Array de longs con entradas de tamaño fijo empaquetadas sin relleno (formato de Litematica).</summary>
public readonly struct PackedLongArray(long[] data, int bits)
{
    private readonly ulong _mask = (1UL << bits) - 1;

    /// <summary>Bits por entrada que usa Litematica: mínimo 2.</summary>
    public static int LitematicaBits(int paletteSize) =>
        Math.Max(2, paletteSize <= 1 ? 1 : 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)(paletteSize - 1)));

    public int Get(long index)
    {
        long startOffset = index * bits;
        int startArr = (int)(startOffset >> 6);
        int endArr = (int)(((index + 1) * bits - 1) >> 6);
        int startBit = (int)(startOffset & 63);
        ulong value = (ulong)data[startArr] >> startBit;
        if (startArr != endArr)
            value |= (ulong)data[endArr] << (64 - startBit);
        return (int)(value & _mask);
    }

    public static long[] Pack(IReadOnlyList<int> values, int bits)
    {
        var result = new long[((long)values.Count * bits + 63) / 64];
        ulong mask = (1UL << bits) - 1;
        for (int i = 0; i < values.Count; i++)
        {
            ulong v = (ulong)values[i] & mask;
            long startOffset = (long)i * bits;
            int startArr = (int)(startOffset >> 6);
            int endArr = (int)(((long)(i + 1) * bits - 1) >> 6);
            int startBit = (int)(startOffset & 63);
            result[startArr] = (long)(((ulong)result[startArr] & ~(mask << startBit)) | (v << startBit));
            if (startArr != endArr)
            {
                int endBits = 64 - startBit;
                result[endArr] = (long)(((ulong)result[endArr] & ~(mask >> endBits)) | (v >> endBits));
            }
        }
        return result;
    }
}
