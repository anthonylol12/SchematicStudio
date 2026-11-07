using SchematicStudio.Core.Nbt;

namespace SchematicStudio.Tests;

/// <summary>
/// Construye documentos NBT siguiendo la estructura publicada de cada formato, para probar los
/// lectores de forma determinista. Se escriben a disco (GZip) igual que los archivos reales.
/// </summary>
internal static class TestFiles
{
    public static NbtCompound C(params (string k, NbtTag v)[] tags)
    {
        var c = new NbtCompound();
        foreach (var (k, v) in tags) c[k] = v;
        return c;
    }

    public static NbtList L(NbtTagType type, params NbtTag[] items) => new(type, items);
    public static NbtString S(string v) => new(v);
    public static NbtInt I(int v) => new(v);
    public static NbtShort Sh(short v) => new(v);

    public static byte[] VarInts(IEnumerable<int> values)
    {
        var bytes = new List<byte>();
        foreach (var value in values)
        {
            uint v = (uint)value;
            while ((v & ~0x7Fu) != 0)
            {
                bytes.Add((byte)((v & 0x7F) | 0x80));
                v >>= 7;
            }
            bytes.Add((byte)v);
        }
        return bytes.ToArray();
    }

    public static string Write(NbtDocument doc, string extension)
    {
        var dir = Path.Combine(Path.GetTempPath(), "SchematicStudioTests");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, Guid.NewGuid().ToString("N") + extension);
        NbtSerializer.WriteFile(path, doc);
        return path;
    }
}
