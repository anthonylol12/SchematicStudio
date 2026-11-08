using SchematicStudio.Core.Model;
using SchematicStudio.Core.Nbt;
using SchematicStudio.SchematicReader;
using SchematicStudio.SchematicReader.Formats;
using SchematicStudio.Core.Legacy;
using static SchematicStudio.Tests.TestFiles;

namespace SchematicStudio.Tests;

public class ReaderTests
{
    private readonly SchematicImporter _importer = new();

    // Construcción de prueba 3×2×2 (X×Y×Z). Índice = (y*L + z)*W + x.
    private static readonly string[] Expected =
    [
        "minecraft:stone", "minecraft:air", "minecraft:oak_stairs[facing=east,half=bottom]",
        "minecraft:air", "minecraft:glass", "minecraft:stone",
        "minecraft:orange_wool", "minecraft:air", "minecraft:air",
        "minecraft:stone", "minecraft:stone", "minecraft:glass",
    ];

    private static void AssertMatchesExpected(Schematic s)
    {
        Assert.Equal((3, 2, 2), (s.Width, s.Height, s.Length));
        for (int i = 0; i < Expected.Length; i++)
        {
            var p = s.PositionOf(i);
            Assert.Equal(Expected[i], s.GetBlock(p.X, p.Y, p.Z).ToString());
        }
    }

    private static (NbtCompound palette, byte[] data) SpongePalette()
    {
        var names = Expected.Distinct().ToList();
        var palette = new NbtCompound();
        for (int i = 0; i < names.Count; i++) palette[names[i]] = I(i);
        return (palette, VarInts(Expected.Select(e => names.IndexOf(e))));
    }

    [Fact]
    public void Sponge_V2_ReadsBlocksOffsetAndBlockEntities()
    {
        var (palette, data) = SpongePalette();
        var root = C(
            ("Version", I(2)), ("DataVersion", I(3465)),
            ("Width", Sh(3)), ("Height", Sh(2)), ("Length", Sh(2)),
            ("PaletteMax", I(palette.Count)), ("Palette", palette), ("BlockData", new NbtByteArray(data)),
            ("Offset", new NbtIntArray([10, 64, -5])),
            ("Metadata", C(("WEOffsetX", I(-1)), ("WEOffsetY", I(0)), ("WEOffsetZ", I(-2)))),
            ("BlockEntities", L(NbtTagType.Compound, C(("Pos", new NbtIntArray([0, 1, 0])), ("Id", S("minecraft:chest")), ("Items", new NbtList())))));
        var path = Write(new NbtDocument("Schematic", root), ".schem");

        var result = _importer.Import(path);
        var s = result.Schematic;
        AssertMatchesExpected(s);
        Assert.Equal(SchematicFormat.SpongeV2, s.SourceFormat);
        Assert.Equal(3465, s.DataVersion);
        // v2: Offset = esquina mínima en el mundo (10,64,-5); WEOffset = esquina mínima − origen (-1,0,-2).
        Assert.Equal(new Int3(1, 0, 2), s.Origin);
        Assert.Equal(new Int3(11, 64, -3), s.WorldOrigin);
        var be = Assert.Single(s.BlockEntities);
        Assert.Equal("minecraft:chest", be.Id);
        Assert.True(be.Data.Contains("Items"));
        Assert.Contains("1.20.1", result.Analysis.VersionDescription);
        Assert.Equal(8, result.Analysis.TotalBlocks);
    }

    [Fact]
    public void Sponge_V3_ReadsNestedBlocksContainer()
    {
        var (palette, data) = SpongePalette();
        var inner = C(
            ("Version", I(3)), ("DataVersion", I(3953)),
            ("Width", Sh(3)), ("Height", Sh(2)), ("Length", Sh(2)),
            ("Offset", new NbtIntArray([0, 0, 0])),
            ("Blocks", C(("Palette", palette), ("Data", new NbtByteArray(data)),
                ("BlockEntities", L(NbtTagType.Compound, C(("Pos", new NbtIntArray([2, 0, 0])), ("Id", S("minecraft:sign")), ("Data", C(("front_text", C())))))))));
        var path = Write(new NbtDocument("", C(("Schematic", inner))), ".schem");

        var s = _importer.Import(path).Schematic;
        AssertMatchesExpected(s);
        Assert.Equal(SchematicFormat.SpongeV3, s.SourceFormat);
        Assert.True(Assert.Single(s.BlockEntities).Data.Contains("front_text"));
    }

    [Fact]
    public void Sponge_VarIntsAbove127_AreDecoded()
    {
        // Paleta de 300 entradas: los índices ≥ 128 ocupan dos bytes.
        var palette = new NbtCompound { ["minecraft:air"] = I(0) };
        for (int i = 1; i < 300; i++) palette[$"minecraft:test_{i}"] = I(i);
        var values = new[] { 0, 127, 128, 299 };
        var root = C(("Version", I(2)), ("Width", Sh(4)), ("Height", Sh(1)), ("Length", Sh(1)),
            ("Palette", palette), ("BlockData", new NbtByteArray(VarInts(values))));
        var s = _importer.Import(Write(new NbtDocument("Schematic", root), ".schem")).Schematic;
        Assert.Equal("minecraft:test_127", s.GetBlock(1, 0, 0).Name);
        Assert.Equal("minecraft:test_128", s.GetBlock(2, 0, 0).Name);
        Assert.Equal("minecraft:test_299", s.GetBlock(3, 0, 0).Name);
    }

    [Fact]
    public void Sponge_InvalidPaletteReference_Throws()
    {
        var root = C(("Version", I(2)), ("Width", Sh(1)), ("Height", Sh(1)), ("Length", Sh(1)),
            ("Palette", C(("minecraft:air", I(0)))), ("BlockData", new NbtByteArray(VarInts([5]))));
        var path = Write(new NbtDocument("Schematic", root), ".schem");
        Assert.Throws<NbtFormatException>(() => _importer.Import(path));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(13)]
    public void PackedLongArray_RoundTripsAcrossLongBoundaries(int bits)
    {
        var rnd = new Random(bits);
        var values = Enumerable.Range(0, 1000).Select(_ => rnd.Next(1 << bits)).ToList();
        var packed = PackedLongArray.Pack(values, bits);
        var unpacker = new PackedLongArray(packed, bits);
        for (int i = 0; i < values.Count; i++) Assert.Equal(values[i], unpacker.Get(i));
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 2)]
    [InlineData(4, 2)]
    [InlineData(5, 3)]
    [InlineData(17, 5)]
    [InlineData(256, 8)]
    [InlineData(257, 9)]
    public void Litematica_BitsPerEntry(int paletteSize, int bits) =>
        Assert.Equal(bits, LitematicaReader.BitsFor(paletteSize));

    private static NbtCompound LitematicRegion(Int3 position, Int3 size, IReadOnlyList<string> blocks)
    {
        var names = new List<string> { "minecraft:air" };
        names.AddRange(blocks.Where(b => b != "minecraft:air").Distinct());
        var paletteList = new NbtList(NbtTagType.Compound);
        foreach (var n in names)
        {
            var st = BlockState.Parse(n);
            var entry = C(("Name", S(st.Name)));
            if (st.Properties.Count > 0)
            {
                var props = new NbtCompound();
                foreach (var (k, v) in st.Properties) props[k] = S(v);
                entry["Properties"] = props;
            }
            paletteList.Add(entry);
        }
        int bits = LitematicaReader.BitsFor(names.Count);
        var packed = PackedLongArray.Pack(blocks.Select(b => names.IndexOf(b)).ToList(), bits);
        return C(
            ("Position", C(("x", I(position.X)), ("y", I(position.Y)), ("z", I(position.Z)))),
            ("Size", C(("x", I(size.X)), ("y", I(size.Y)), ("z", I(size.Z)))),
            ("BlockStatePalette", paletteList),
            ("BlockStates", new NbtLongArray(packed)),
            ("TileEntities", L(NbtTagType.Compound, C(("x", I(1)), ("y", I(0)), ("z", I(0)), ("id", S("minecraft:chest"))))),
            ("Entities", new NbtList()));
    }

    [Fact]
    public void Litematica_SingleRegion_ReadsBlocks()
    {
        var root = C(
            ("Version", I(6)), ("MinecraftDataVersion", I(3700)),
            ("Metadata", C(("Name", S("Casa")), ("Author", S("Tester")))),
            ("Regions", C(("Casa", LitematicRegion(Int3.Zero, new Int3(3, 2, 2), Expected)))));
        var s = _importer.Import(Write(new NbtDocument("", root), ".litematic")).Schematic;
        AssertMatchesExpected(s);
        Assert.Equal("Casa", s.Name);
        Assert.Equal("Tester", s.Author);
        Assert.Equal(3700, s.DataVersion);
        Assert.Equal(new Int3(1, 0, 0), Assert.Single(s.BlockEntities).Position);
    }

    [Fact]
    public void Litematica_NegativeSizeAndMultipleRegions_AreMerged()
    {
        // Región A: 2×1×1 en (0,0,0). Región B: tamaño x=-2 desde (5,0,0) → ocupa x=4..5.
        var a = LitematicRegion(Int3.Zero, new Int3(2, 1, 1), ["minecraft:stone", "minecraft:dirt"]);
        var b = LitematicRegion(new Int3(5, 0, 0), new Int3(-2, 1, 1), ["minecraft:gold_block", "minecraft:iron_block"]);
        var root = C(("Version", I(6)), ("MinecraftDataVersion", I(3700)), ("Regions", C(("A", a), ("B", b))));
        var path = Write(new NbtDocument("", root), ".litematic");

        var result = _importer.Import(path);
        var s = result.Schematic;
        Assert.Equal((6, 1, 1), (s.Width, s.Height, s.Length));
        Assert.Equal("minecraft:stone", s.GetBlock(0, 0, 0).Name);
        Assert.Equal("minecraft:dirt", s.GetBlock(1, 0, 0).Name);
        Assert.True(s.GetBlock(2, 0, 0).IsAir);
        Assert.Equal("minecraft:gold_block", s.GetBlock(4, 0, 0).Name);
        Assert.Equal("minecraft:iron_block", s.GetBlock(5, 0, 0).Name);
        Assert.Contains(result.Warnings, w => w.Contains("2 regiones"));
    }

    [Fact]
    public void StructureNbt_MissingPositionsAreStructureVoid()
    {
        var palette = L(NbtTagType.Compound,
            C(("Name", S("minecraft:stone"))),
            C(("Name", S("minecraft:oak_stairs")), ("Properties", C(("facing", S("east")), ("half", S("bottom")), ("shape", S("straight")), ("waterlogged", S("false"))))),
            C(("Name", S("minecraft:air"))));
        var blocks = L(NbtTagType.Compound,
            C(("state", I(0)), ("pos", L(NbtTagType.Int, I(0), I(0), I(0)))),
            C(("state", I(1)), ("pos", L(NbtTagType.Int, I(1), I(0), I(0))), ("nbt", C(("id", S("minecraft:test"))))),
            C(("state", I(2)), ("pos", L(NbtTagType.Int, I(0), I(1), I(0)))));
        var root = C(("DataVersion", I(3955)), ("size", L(NbtTagType.Int, I(2), I(2), I(1))),
            ("palette", palette), ("blocks", blocks), ("entities", new NbtList()));
        var result = _importer.Import(Write(new NbtDocument("", root), ".nbt"));
        var s = result.Schematic;

        Assert.Equal(SchematicFormat.StructureNbt, s.SourceFormat);
        Assert.Equal("minecraft:stone", s.GetBlock(0, 0, 0).Name);
        Assert.Equal("east", s.GetBlock(1, 0, 0).Properties["facing"]);
        Assert.True(s.GetBlock(0, 1, 0).IsAir);
        Assert.Equal("minecraft:structure_void", s.GetBlock(1, 1, 0).Name);
        Assert.Equal(1, result.Analysis.StructureVoidCount);
        Assert.Equal(2, result.Analysis.TotalBlocks);
        Assert.Single(s.BlockEntities);
    }

    [Fact]
    public void McEdit_TranslatesLegacyIdsAndAddBlocks()
    {
        // 4×1×1: piedra granito (1:1), lana naranja (35:1), escalera de roble (53:0 → east), ID 300 con AddBlocks.
        var blocks = new byte[] { 1, 35, 53, 300 & 0xFF };
        var data = new byte[] { 1, 1, 0, 0 };
        // Índice 3 es impar → nibble alto del byte 1 de AddBlocks: (300 >> 8) = 1.
        var add = new byte[] { 0x00, 0x10 };
        var root = C(("Width", Sh(4)), ("Height", Sh(1)), ("Length", Sh(1)), ("Materials", S("Alpha")),
            ("Blocks", new NbtByteArray(blocks)), ("Data", new NbtByteArray(data)), ("AddBlocks", new NbtByteArray(add)),
            ("TileEntities", new NbtList()), ("Entities", new NbtList()));
        var result = _importer.Import(Write(new NbtDocument("Schematic", root), ".schematic"));
        var s = result.Schematic;

        Assert.Equal(SchematicFormat.McEdit, s.SourceFormat);
        Assert.Equal("minecraft:granite", s.GetBlock(0, 0, 0).Name);
        Assert.Equal("minecraft:orange_wool", s.GetBlock(1, 0, 0).Name);
        Assert.Equal("minecraft:oak_stairs[facing=east,half=bottom,shape=straight]", s.GetBlock(2, 0, 0).ToString()); // forma calculada con los vecinos
        Assert.Equal("schematicstudio:legacy_300_0", s.GetBlock(3, 0, 0).Name);
        Assert.Contains(result.Warnings, w => w.Contains("300:0"));
    }

    [Fact]
    public void McEdit_CombinesHalvesOfDoorsAndDoublePlants()
    {
        // Columna 0: girasol (175:0 abajo, 175:8 arriba). Columna 1: puerta de roble mirando al sur, abierta, bisagra derecha.
        var blocks = new byte[] { 175, 64, 175, 64 };            // índice = (y*L + z)*W + x con W=2, L=1
        var data = new byte[] { 0, 1 | 4, 8, 8 | 1 };
        var root = C(("Width", Sh(2)), ("Height", Sh(2)), ("Length", Sh(1)), ("Materials", S("Alpha")),
            ("Blocks", new NbtByteArray(blocks)), ("Data", new NbtByteArray(data)));
        var s = _importer.Import(Write(new NbtDocument("Schematic", root), ".schematic")).Schematic;
        Assert.Equal("minecraft:sunflower[half=upper]", s.GetBlock(0, 1, 0).ToString());
        var lower = s.GetBlock(1, 0, 0);
        var upper = s.GetBlock(1, 1, 0);
        foreach (var half in new[] { lower, upper })
        {
            Assert.Equal("south", half.Properties["facing"]);
            Assert.Equal("true", half.Properties["open"]);
            Assert.Equal("right", half.Properties["hinge"]);
        }
        Assert.Equal("upper", upper.Properties["half"]);
    }

    [Theory]
    [InlineData(17, 4, "minecraft:oak_log[axis=x]")]
    [InlineData(162, 1, "minecraft:dark_oak_log[axis=y]")]
    [InlineData(44, 8, "minecraft:smooth_stone_slab[type=top]")]
    [InlineData(159, 14, "minecraft:red_terracotta")]
    [InlineData(251, 8, "minecraft:light_gray_concrete")]
    [InlineData(50, 5, "minecraft:torch")]
    [InlineData(50, 2, "minecraft:wall_torch[facing=west]")]
    [InlineData(235, 0, "minecraft:white_glazed_terracotta[facing=south]")]
    public void LegacyMapping_KnownValues(int id, int data, string expected) =>
        Assert.Equal(expected, LegacyBlockMapping.Map(id, data).ToString());

    [Fact]
    public void Detection_UsesContentNotExtension()
    {
        var (palette, data) = SpongePalette();
        var root = C(("Version", I(2)), ("Width", Sh(3)), ("Height", Sh(2)), ("Length", Sh(2)),
            ("Palette", palette), ("BlockData", new NbtByteArray(data)));
        var result = _importer.Import(Write(new NbtDocument("Schematic", root), ".nbt"));
        Assert.Equal(SchematicFormat.SpongeV2, result.Schematic.SourceFormat);
        Assert.Contains(result.Warnings, w => w.Contains("extensión"));
    }

    [Fact]
    public void Import_DoesNotModifyOriginalFile()
    {
        var (palette, data) = SpongePalette();
        var root = C(("Version", I(2)), ("Width", Sh(3)), ("Height", Sh(2)), ("Length", Sh(2)),
            ("Palette", palette), ("BlockData", new NbtByteArray(data)));
        var path = Write(new NbtDocument("Schematic", root), ".schem");
        var before = File.ReadAllBytes(path);
        var stamp = File.GetLastWriteTimeUtc(path);
        _importer.Import(path);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(path));
    }

    [Fact]
    public void Import_UnknownNbt_ThrowsUnsupported()
    {
        var path = Write(new NbtDocument("", C(("foo", I(1)))), ".schem");
        Assert.Throws<UnsupportedSchematicException>(() => _importer.Import(path));
    }

    [Fact]
    public void Import_Cancellation_Throws()
    {
        var (palette, data) = SpongePalette();
        var root = C(("Version", I(2)), ("Width", Sh(3)), ("Height", Sh(2)), ("Length", Sh(2)),
            ("Palette", palette), ("BlockData", new NbtByteArray(data)));
        var path = Write(new NbtDocument("Schematic", root), ".schem");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => _importer.Import(path, cts.Token));
    }
}
