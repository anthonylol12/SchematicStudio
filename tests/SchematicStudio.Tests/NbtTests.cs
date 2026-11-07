using SchematicStudio.Core.Nbt;
using static SchematicStudio.Tests.TestFiles;

namespace SchematicStudio.Tests;

public class NbtTests
{
    [Theory]
    [InlineData(NbtCompression.None)]
    [InlineData(NbtCompression.GZip)]
    [InlineData(NbtCompression.ZLib)]
    public void RoundTrip_PreservesAllTagTypes(NbtCompression compression)
    {
        var root = C(
            ("b", new NbtByte(-5)),
            ("s", new NbtShort(-1234)),
            ("i", new NbtInt(int.MinValue)),
            ("l", new NbtLong(long.MaxValue)),
            ("f", new NbtFloat(3.5f)),
            ("d", new NbtDouble(-0.125)),
            ("ba", new NbtByteArray([1, 2, 255])),
            ("str", S("Árbol \0 nulo 😀")),
            ("ia", new NbtIntArray([1, -2, 3])),
            ("la", new NbtLongArray([long.MinValue, 0, 42])),
            ("list", L(NbtTagType.Compound, C(("x", I(1))), C(("x", I(2))))),
            ("empty", new NbtList()),
            ("nested", C(("inner", C(("deep", S("ok")))))));

        using var ms = new MemoryStream();
        NbtSerializer.Write(ms, new NbtDocument("raíz", root, compression));
        ms.Position = 0;
        var doc = NbtSerializer.Read(ms);

        Assert.Equal("raíz", doc.RootName);
        Assert.Equal(compression, doc.Compression);
        var r = doc.Root;
        Assert.Equal(-5, r.Get<NbtByte>("b").Value);
        Assert.Equal(-1234, r.Get<NbtShort>("s").Value);
        Assert.Equal(int.MinValue, r.Get<NbtInt>("i").Value);
        Assert.Equal(long.MaxValue, r.Get<NbtLong>("l").Value);
        Assert.Equal(3.5f, r.Get<NbtFloat>("f").Value);
        Assert.Equal(-0.125, r.Get<NbtDouble>("d").Value);
        Assert.Equal(new byte[] { 1, 2, 255 }, r.Get<NbtByteArray>("ba").Value);
        Assert.Equal("Árbol \0 nulo 😀", r.Get<NbtString>("str").Value);
        Assert.Equal(new[] { 1, -2, 3 }, r.Get<NbtIntArray>("ia").Value);
        Assert.Equal(new[] { long.MinValue, 0, 42 }, r.Get<NbtLongArray>("la").Value);
        Assert.Equal(2, r.Get<NbtList>("list").Count);
        Assert.Equal(0, r.Get<NbtList>("empty").Count);
        Assert.Equal("ok", r.Get<NbtCompound>("nested").Get<NbtCompound>("inner").TryGetString("deep"));
    }

    [Fact]
    public void ModifiedUtf8_EncodesNullAsTwoBytes()
    {
        Assert.Equal(new byte[] { 0xC0, 0x80 }, ModifiedUtf8.Encode("\0"));
        // Carácter suplementario: dos suplentes de 3 bytes = 6 bytes.
        Assert.Equal(6, ModifiedUtf8.Encode("😀").Length);
    }

    [Fact]
    public void Read_TruncatedData_Throws()
    {
        using var ms = new MemoryStream();
        NbtSerializer.Write(ms, new NbtDocument("", C(("a", new NbtIntArray([1, 2, 3, 4]))), NbtCompression.None));
        var bytes = ms.ToArray()[..^6];
        Assert.Throws<NbtFormatException>(() => NbtSerializer.Read(new MemoryStream(bytes)));
    }

    [Fact]
    public void Read_NotNbt_Throws()
    {
        Assert.Throws<NbtFormatException>(() => NbtSerializer.Read(new MemoryStream("hola mundo"u8.ToArray())));
    }
}
