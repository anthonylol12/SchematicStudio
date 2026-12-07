using SchematicStudio.Core.Legacy;
using SchematicStudio.Core.Model;
using SchematicStudio.Core.Nbt;
using SchematicStudio.FormatConverter;
using SchematicStudio.SchematicReader;
using SchematicStudio.VersionDatabase;

namespace SchematicStudio.Tests;

public class LegacyRoundTripTests
{
    [Fact]
    public void EveryLegacyIdRoundTripsThroughModernState()
    {
        // Para todo id:data vanilla: legacy → moderno → legacy → moderno debe dar el mismo estado.
        int checkedCount = 0;
        for (int id = 0; id < 256; id++)
        for (int data = 0; data < 16; data++)
        {
            var modern = LegacyBlockMapping.Map(id, data);
            if (modern.Namespace != "minecraft") continue;
            Assert.True(LegacyBlockReverseMapping.TryMap(modern, out var back, out _), $"{id}:{data} {modern}");
            Assert.Equal(modern, LegacyBlockMapping.Map(back.Id, back.Data));
            checkedCount++;
        }
        Assert.True(checkedCount > 2000);
    }

    [Theory]
    [InlineData("minecraft:oak_stairs[facing=north,half=bottom,shape=straight,waterlogged=false]", 53, 3)]
    [InlineData("minecraft:oak_door[facing=east,half=lower,hinge=left,open=false,powered=false]", 64, 0)]
    [InlineData("minecraft:oak_door[facing=east,half=upper,hinge=right,open=false,powered=false]", 64, 9)]
    [InlineData("minecraft:red_bed[facing=north,occupied=false,part=head]", 26, 10)]
    [InlineData("minecraft:chest[facing=south,type=single,waterlogged=false]", 54, 3)]
    [InlineData("minecraft:furnace[facing=west,lit=false]", 61, 4)]
    [InlineData("minecraft:furnace[facing=west,lit=true]", 62, 4)]
    [InlineData("minecraft:oak_leaves[distance=7,persistent=false,waterlogged=false]", 18, 4)]
    [InlineData("minecraft:wall_torch[facing=south]", 50, 3)]
    [InlineData("minecraft:torch", 50, 5)]
    [InlineData("minecraft:water[level=0]", 9, 0)]
    [InlineData("minecraft:sunflower[half=upper]", 175, 8)]
    [InlineData("minecraft:orange_concrete", 251, 1)]
    [InlineData("minecraft:observer[facing=up,powered=false]", 218, 1)]
    public void ModernStates_MapToExpectedLegacyIds(string state, int id, int data)
    {
        Assert.True(LegacyBlockReverseMapping.TryMap(BlockState.Parse(state), out var legacy, out _));
        Assert.Equal((id, data), (legacy.Id, legacy.Data));
    }

    [Fact]
    public void ModernOnlyBlock_HasNoLegacyId() =>
        Assert.False(LegacyBlockReverseMapping.TryMap(BlockState.Parse("cherry_planks"), out _, out _));
}

public class ExportRoundTripTests
{
    private static GameVersion Modern(string id, int dv, IEnumerable<string> blocks) =>
        new() { Id = id, DataVersion = dv, IsLegacy = false, Source = "test", Blocks = blocks.Select(b => "minecraft:" + b).ToHashSet() };

    private static readonly string[] Blocks =
    [
        "stone", "orange_concrete", "oak_stairs", "oak_slab", "oak_door", "chest", "glass", "oak_leaves",
        "short_grass", "iron_chain", "cherry_planks", "red_bed", "wall_torch", "torch", "water",
    ];

    private static (BlockDatabase db, GameVersion v26, GameVersion v120, GameVersion v112) Db()
    {
        var v26 = Modern("26.3", 5023, Blocks);
        var v120 = Modern("1.20.1", 3465, Blocks.Where(b => b != "iron_chain").Append("chain").Select(b => b == "short_grass" ? "grass" : b));
        // En la base de datos los nombres están siempre normalizados al actual.
        v120 = Modern("1.20.1", 3465, Blocks.Where(b => b != "cherry_planks"));
        var v112 = LegacyVersions.Create().Single(v => v.Id == "1.12.2");
        return (new BlockDatabase([v26, v120, v112], new Dictionary<string, BlockVisual>(), null), v26, v120, v112);
    }

    /// <summary>Construcción variada: orientaciones, mitades de puerta, entidad de bloque, entidad y aire.</summary>
    private static Schematic Sample()
    {
        var s = new Schematic(6, 3, 4) { Origin = new Int3(1, 0, 2), WorldOrigin = new Int3(-3, 64, 10), Name = "prueba" };
        s.SetBlock(0, 0, 0, BlockState.Parse("stone"));
        s.SetBlock(1, 0, 0, BlockState.Parse("orange_concrete"));
        s.SetBlock(2, 0, 0, BlockState.Parse("oak_stairs[facing=west,half=top,shape=straight,waterlogged=false]"));
        s.SetBlock(3, 0, 0, BlockState.Parse("oak_slab[type=top,waterlogged=false]"));
        s.SetBlock(4, 0, 1, BlockState.Parse("oak_door[facing=north,half=lower,hinge=left,open=true,powered=false]"));
        s.SetBlock(4, 1, 1, BlockState.Parse("oak_door[facing=north,half=upper,hinge=left,open=true,powered=false]"));
        s.SetBlock(0, 0, 2, BlockState.Parse("chest[facing=east,type=single,waterlogged=false]"));
        s.SetBlock(1, 1, 2, BlockState.Parse("glass"));
        s.SetBlock(2, 2, 3, BlockState.Parse("oak_leaves[distance=7,persistent=true,waterlogged=false]"));
        s.SetBlock(3, 0, 3, BlockState.Parse("short_grass"));
        s.SetBlock(5, 2, 3, BlockState.Parse("iron_chain[axis=y,waterlogged=false]"));
        s.SetBlock(5, 0, 0, BlockState.Parse("cherry_planks"));
        var items = new NbtList(NbtTagType.Compound);
        items.Add(new NbtCompound { ["Slot"] = new NbtByte(0), ["id"] = new NbtString("minecraft:diamond"), ["count"] = new NbtInt(3) });
        s.BlockEntities.Add(new BlockEntityData(new Int3(0, 0, 2), "minecraft:chest", new NbtCompound { ["Items"] = items }));
        s.Entities.Add(new EntityData(new Double3(1.5, 1, 1.5), "minecraft:armor_stand", new NbtCompound { ["Invisible"] = new NbtByte(1) }));
        return s;
    }

    private static string OutPath(string ext) =>
        Path.Combine(Path.GetTempPath(), "SchematicStudioTests", "export_" + Guid.NewGuid().ToString("N") + ext);

    [Theory]
    [InlineData(ExportFormat.SpongeV3)]
    [InlineData(ExportFormat.SpongeV2)]
    [InlineData(ExportFormat.Litematica)]
    [InlineData(ExportFormat.StructureNbt)]
    public void ModernFormats_RoundTripExactly(ExportFormat format)
    {
        var (db, v26, _, _) = Db();
        var s = Sample();
        var plan = SchematicExporter.Plan(new ExportRequest { Source = s, SourceVersion = v26, TargetVersion = v26, Format = format }, db);
        Assert.True(plan.CanExport, string.Join(" ", plan.Errors));
        Assert.Equal(0, plan.LostBlocks);

        var result = SchematicExporter.Export(plan, OutPath(ExportFormatInfo.Extension(format)));
        Assert.True(result.Verified, string.Join("\n", result.VerificationNotes));

        var read = new SchematicImporter().Import(result.Path).Schematic;
        Assert.Equal(5023, read.DataVersion);
        Assert.Equal((6, 3, 4), (read.Width, read.Height, read.Length));
        Assert.Equal("minecraft:oak_stairs[facing=west,half=top,shape=straight,waterlogged=false]", read.GetBlock(2, 0, 0).ToString());
        Assert.Equal("upper", read.GetBlock(4, 1, 1).Properties["half"]);
        var chest = Assert.Single(read.BlockEntities);
        Assert.Equal(new Int3(0, 0, 2), chest.Position);
        Assert.Equal("minecraft:chest", chest.Id);
        Assert.True(chest.Data.Contains("Items"));
        Assert.Single(read.Entities);
        // El punto de pegado se conserva en todos los formatos que lo guardan, y la posición en el mundo en los de WorldEdit.
        if (format != ExportFormat.StructureNbt) Assert.Equal(new Int3(1, 0, 2), read.Origin);
        if (format is ExportFormat.SpongeV2 or ExportFormat.SpongeV3) Assert.Equal(new Int3(-3, 64, 10), read.WorldOrigin);
    }

    [Theory]
    [InlineData(ExportFormat.SpongeV3)]
    [InlineData(ExportFormat.SpongeV2)]
    [InlineData(ExportFormat.Litematica)]
    public void TransformedModel_ExportsBlocksOriginAndWorldPosition(ExportFormat format)
    {
        var (db, v26, _, _) = Db();
        var s = TransformEngine.SchematicTransform.Mirror(TransformEngine.SchematicTransform.Rotate(Sample(), 1), TransformEngine.MirrorAxis.Z);
        s.Origin += new Int3(0, -2, 1); // además, modelo movido respecto al origen
        var plan = SchematicExporter.Plan(new ExportRequest { Source = s, SourceVersion = v26, TargetVersion = v26, Format = format }, db);
        var result = SchematicExporter.Export(plan, OutPath(ExportFormatInfo.Extension(format)));
        Assert.True(result.Verified, string.Join("\n", result.VerificationNotes));

        var read = new SchematicImporter().Import(result.Path).Schematic;
        Assert.Equal((s.Width, s.Height, s.Length), (read.Width, read.Height, read.Length));
        for (int y = 0; y < s.Height; y++)
        for (int z = 0; z < s.Length; z++)
        for (int x = 0; x < s.Width; x++)
            Assert.Equal(s.GetBlock(x, y, z), read.GetBlock(x, y, z));
        Assert.Equal(s.Origin, read.Origin);
        if (format != ExportFormat.Litematica) Assert.Equal(s.WorldOrigin, read.WorldOrigin);
        Assert.Equal(s.BlockEntities[0].Position, Assert.Single(read.BlockEntities).Position);
    }

    [Fact]
    public void BlockEntitiesOfBlocksExportedAsAir_AreNotWritten()
    {
        var (db, v26, v120, _) = Db();
        var s = Sample();
        // Un bloque con entidad que no existe en 1.20.1 (en la prueba, cherry_planks) y sin sustituto.
        s.BlockEntities.Add(new BlockEntityData(new Int3(5, 0, 0), "minecraft:shelf", new NbtCompound()));
        var plan = SchematicExporter.Plan(new ExportRequest { Source = s, SourceVersion = v26, TargetVersion = v120, Format = ExportFormat.SpongeV2, ApproximateUnmatched = false }, db);
        Assert.Contains(plan.Warnings, w => w.Contains("entidades de bloque") && w.Contains("shelf"));
        Assert.Equal(2, s.BlockEntities.Count); // la construcción original no se modifica
        var result = SchematicExporter.Export(plan, OutPath(".schem"));
        Assert.True(result.Verified, string.Join("\n", result.VerificationNotes));
        var read = new SchematicImporter().Import(result.Path).Schematic;
        Assert.Equal(new Int3(0, 0, 2), Assert.Single(read.BlockEntities).Position);
    }

    [Fact]
    public void ExportToOlderModernVersion_ConvertsAndUsesOldNames()
    {
        var (db, v26, v120, _) = Db();
        var plan = SchematicExporter.Plan(new ExportRequest { Source = Sample(), SourceVersion = v26, TargetVersion = v120, Format = ExportFormat.SpongeV2 }, db);
        // cherry_planks no existe en la «1.20.1» de prueba y no hay colores para buscar sustituto → aire, con aviso.
        Assert.Equal(1, plan.LostBlocks);
        Assert.Contains(plan.Warnings, w => w.Contains("cherry_planks"));
        var result = SchematicExporter.Export(plan, OutPath(".schem"));
        Assert.True(result.Verified, string.Join("\n", result.VerificationNotes));
        var read = new SchematicImporter().Import(result.Path).Schematic;
        Assert.Equal(3465, read.DataVersion);
        Assert.Equal("minecraft:grass", read.GetBlock(3, 0, 3).Name);   // nombre de 1.20.1
        Assert.Equal("minecraft:chain", read.GetBlock(5, 2, 3).Name);   // nombre anterior a 1.21.9
        Assert.True(read.GetBlock(5, 0, 0).IsAir);
    }

    [Fact]
    public void Structure_26_3_UsesIdKeys_AndOlderVersionsUseNameKeys()
    {
        // Comprobado con las estructuras oficiales: 26.2 usa {Name, Properties} y 26.3 {id, properties}.
        var (db, v26, v120, _) = Db();
        string Write(GameVersion target)
        {
            var s = Sample();
            s.DataVersion = target.DataVersion;
            var plan = SchematicExporter.Plan(new ExportRequest { Source = s, SourceVersion = target, TargetVersion = target, Format = ExportFormat.StructureNbt }, db);
            var r = SchematicExporter.Export(plan, OutPath(".nbt"));
            Assert.True(r.Verified, string.Join("\n", r.VerificationNotes));
            return r.Path;
        }
        var newer = NbtSerializer.ReadFile(Write(v26)).Root.Get<NbtList>("palette").OfTagType<NbtCompound>().First(p => p.Count > 1);
        Assert.True(newer.Contains("id") && newer.Contains("properties") && !newer.Contains("Name"));
        var older = NbtSerializer.ReadFile(Write(v120)).Root.Get<NbtList>("palette").OfTagType<NbtCompound>().First(p => p.Count > 1);
        Assert.True(older.Contains("Name") && older.Contains("Properties") && !older.Contains("id"));
    }

    [Fact]
    public void UpgradeToNewerVersion_KeepsOriginalDataVersionForTheGameDataFixer()
    {
        var (db, v26, v120, _) = Db();
        var s = Sample();
        s.DataVersion = 3465;                       // construcción de 1.20.1
        s.SetBlock(3, 0, 3, BlockState.Parse("grass"));
        var plan = SchematicExporter.Plan(new ExportRequest { Source = s, SourceVersion = v120, TargetVersion = v26, Format = ExportFormat.SpongeV3 }, db);
        Assert.Contains(plan.Info, i => i.Contains("DataFixer"));
        var r = SchematicExporter.Export(plan, OutPath(".schem"));
        Assert.True(r.Verified, string.Join("\n", r.VerificationNotes));
        var read = new SchematicImporter().Import(r.Path).Schematic;
        Assert.Equal(3465, read.DataVersion);                          // Minecraft 26.3 lo actualizará al cargar
        Assert.Equal("minecraft:grass", read.GetBlock(3, 0, 3).Name);  // nombre de 1.20.1
    }

    [Fact]
    public void McEdit_WritesLegacyIdsWithOrientation()
    {
        var (db, v26, _, v112) = Db();
        var plan = SchematicExporter.Plan(new ExportRequest { Source = Sample(), SourceVersion = v26, TargetVersion = v112, Format = ExportFormat.McEdit }, db);
        Assert.True(plan.CanExport, string.Join(" ", plan.Errors));
        var result = SchematicExporter.Export(plan, OutPath(".schematic"));
        Assert.True(result.Verified, string.Join("\n", result.VerificationNotes));

        var doc = NbtSerializer.ReadFile(result.Path);
        var blocks = doc.Root.Get<NbtByteArray>("Blocks").Value;
        var data = doc.Root.Get<NbtByteArray>("Data").Value;
        var s = plan.Prepared;
        int Index(int x, int y, int z) => s.IndexOf(x, y, z);
        Assert.Equal((53, 4 | 1), (blocks[Index(2, 0, 0)], data[Index(2, 0, 0)] & 0xF)); // escalera oeste, invertida
        Assert.Equal((251, 1), (blocks[Index(1, 0, 0)], data[Index(1, 0, 0)] & 0xF));    // hormigón naranja (1.12)
        Assert.Equal(64, blocks[Index(4, 1, 1)]);
        Assert.True((data[Index(4, 1, 1)] & 8) != 0);                                     // mitad superior de la puerta
        Assert.Equal((54, 5), (blocks[Index(0, 0, 2)], data[Index(0, 0, 2)] & 0xF));    // cofre mirando al este

        var read = new SchematicImporter().Import(result.Path).Schematic;
        Assert.Equal(SchematicFormat.McEdit, read.SourceFormat);
        Assert.Equal("west", read.GetBlock(2, 0, 0).Properties["facing"]);
        Assert.Single(read.BlockEntities);
    }

    [Theory]
    [InlineData(ExportFormat.McEdit, "26.3")]
    [InlineData(ExportFormat.SpongeV3, "1.12.2")]
    [InlineData(ExportFormat.Litematica, "1.12.2")]
    [InlineData(ExportFormat.StructureNbt, "1.12.2")]
    public void IncompatibleFormatAndVersion_IsRejected(ExportFormat format, string version)
    {
        var (db, v26, _, _) = Db();
        var plan = SchematicExporter.Plan(new ExportRequest { Source = Sample(), SourceVersion = v26, TargetVersion = db.Find(version)!, Format = format }, db);
        Assert.False(plan.CanExport);
        Assert.Throws<InvalidOperationException>(() => SchematicExporter.Export(plan, OutPath(".x")));
    }

    [Fact]
    public void Export_NeverOverwritesOriginal_AndBacksUpExistingTarget()
    {
        var (db, v26, _, _) = Db();
        var original = OutPath(".schem");
        var s = Sample();
        var plan = SchematicExporter.Plan(new ExportRequest { Source = s, SourceVersion = v26, TargetVersion = v26, Format = ExportFormat.SpongeV3 }, db);
        SchematicExporter.Export(plan, original);

        var loaded = new SchematicImporter().Import(original).Schematic;
        var plan2 = SchematicExporter.Plan(new ExportRequest { Source = loaded, SourceVersion = v26, TargetVersion = v26, Format = ExportFormat.SpongeV3 }, db);
        Assert.Throws<InvalidOperationException>(() => SchematicExporter.Export(plan2, original));

        var other = OutPath(".schem");
        SchematicExporter.Export(plan2, other);
        var second = SchematicExporter.Export(plan2, other);
        Assert.NotNull(second.BackupPath);
        Assert.True(File.Exists(second.BackupPath));
    }

    [Fact]
    public void StructureWithoutAir_KeepsPositionsEmpty()
    {
        var (db, v26, _, _) = Db();
        var plan = SchematicExporter.Plan(new ExportRequest { Source = Sample(), SourceVersion = v26, TargetVersion = v26, Format = ExportFormat.StructureNbt, IncludeAir = false }, db);
        var result = SchematicExporter.Export(plan, OutPath(".nbt"));
        Assert.True(result.Verified, string.Join("\n", result.VerificationNotes));
        var read = new SchematicImporter().Import(result.Path).Schematic;
        Assert.Equal("minecraft:structure_void", read.GetBlock(5, 1, 0).Name);
    }

    [Fact]
    public void ChainOfFormats_SchemToSchematicToLitematicToNbt()
    {
        // .schem (26.3) → .schematic (1.12.2) → .litematic (1.20.1) → .nbt (26.3): los bloques comunes sobreviven.
        var (db, v26, v120, v112) = Db();
        var importer = new SchematicImporter();
        string Step(Schematic src, GameVersion from, GameVersion to, ExportFormat f)
        {
            var plan = SchematicExporter.Plan(new ExportRequest { Source = src, SourceVersion = from, TargetVersion = to, Format = f }, db);
            var r = SchematicExporter.Export(plan, OutPath(ExportFormatInfo.Extension(f)));
            Assert.True(r.Verified, string.Join("\n", r.VerificationNotes));
            return r.Path;
        }
        var p1 = Step(Sample(), v26, v26, ExportFormat.SpongeV3);
        var p2 = Step(importer.Import(p1).Schematic, v26, v112, ExportFormat.McEdit);
        var p3 = Step(importer.Import(p2).Schematic, v112, v120, ExportFormat.Litematica);
        var p4 = Step(importer.Import(p3).Schematic, v120, v26, ExportFormat.StructureNbt);
        var final = importer.Import(p4).Schematic;
        Assert.Equal("minecraft:orange_concrete", final.GetBlock(1, 0, 0).Name);
        Assert.Equal("west", final.GetBlock(2, 0, 0).Properties["facing"]);
        Assert.Equal("upper", final.GetBlock(4, 1, 1).Properties["half"]);
        Assert.Equal("east", final.GetBlock(0, 0, 2).Properties["facing"]);
    }
}

public class ExportFileNameTests
{
    [Theory]
    // WorldEdit 6 (1.12.2) toma lo que va tras el último punto como extensión: «tree01_1.12.2» fallaba.
    [InlineData("tree01", "1.12.2", ExportFormat.McEdit, "tree01_1-12-2.schematic")]
    [InlineData("Mi casa ñandú", "1.21.11", ExportFormat.SpongeV3, "Mi_casa_nandu_1-21-11.schem")]
    [InlineData("Torre.v2", "26.4-snapshot-7", ExportFormat.Litematica, "Torre-v2_26-4-snapshot-7.litematic")]
    [InlineData("Castillo Grande", "1.20.1", ExportFormat.StructureNbt, "castillo_grande_1-20-1.nbt")]
    [InlineData("???", "1.12.2", ExportFormat.McEdit, "construccion_1-12-2.schematic")]
    public void SuggestedNameIsSafeForWorldEditAndPlaceTemplate(string name, string version, ExportFormat format, string expected)
    {
        var file = ExportFormatInfo.SuggestedFileName(name, version, format);
        Assert.Equal(expected, file);
        var stem = Path.GetFileNameWithoutExtension(file);
        Assert.DoesNotContain('.', stem);
        Assert.DoesNotContain(' ', file);
    }

    [Fact]
    public void LoadInstructionsUseFullFileName()
    {
        var text = ExportFormatInfo.LoadInstructions(ExportFormat.McEdit, @"C:\x\tree01_1-12-2.schematic");
        Assert.Contains("//schem load tree01_1-12-2.schematic", text);
        Assert.Contains("/place template minecraft:casa_1-20-1", ExportFormatInfo.LoadInstructions(ExportFormat.StructureNbt, "casa_1-20-1.nbt"));
    }
}

public class LegacyOrientationTests
{
    [Theory]
    // Botones y palancas: antes salían siempre con data 0 (pegados al techo) y Minecraft 1.12.2 los rompía al pegarlos.
    [InlineData("minecraft:oak_button[face=wall,facing=north,powered=false]", 143, 4)]
    [InlineData("minecraft:oak_button[face=wall,facing=east,powered=false]", 143, 1)]
    [InlineData("minecraft:stone_button[face=floor,facing=east,powered=false]", 77, 5)]
    [InlineData("minecraft:lever[face=wall,facing=south,powered=true]", 69, 11)]
    [InlineData("minecraft:lever[face=ceiling,facing=south,powered=false]", 69, 7)]
    [InlineData("minecraft:oak_trapdoor[facing=east,half=top,open=true,powered=false,waterlogged=false]", 96, 15)]
    [InlineData("minecraft:vine[east=true,north=false,south=true,up=false,west=false]", 106, 9)]
    [InlineData("minecraft:tripwire_hook[attached=false,facing=west,powered=false]", 131, 1)]
    [InlineData("minecraft:oak_sign[rotation=7,waterlogged=false]", 63, 7)]
    [InlineData("minecraft:red_glazed_terracotta[facing=east]", 249, 3)]
    [InlineData("minecraft:snow[layers=3]", 78, 2)]
    [InlineData("minecraft:wheat[age=7]", 59, 7)]
    public void ModernStateExportsWithItsOrientation(string modern, int id, int data)
    {
        Assert.True(LegacyBlockReverseMapping.TryMap(BlockState.Parse(modern), out var legacy, out _));
        Assert.Equal((id, data), (legacy.Id, legacy.Data));
    }
}

public class BlockEntityCarrierTests
{
    [Theory]
    [InlineData("minecraft:shelf", "spruce_planks", false)]   // estante sustituido por tablones: su contenido sobra
    [InlineData("minecraft:shelf", "spruce_shelf", true)]
    [InlineData("minecraft:sign", "oak_sign", true)]          // cartel de abeto → de roble: el texto se conserva
    [InlineData("minecraft:barrel", "chest", true)]
    [InlineData("Chest", "chest", true)]                      // ids legacy
    [InlineData("MobSpawner", "spawner", true)]
    [InlineData("minecraft:chiseled_bookshelf", "bookshelf", false)]
    [InlineData("minecraft:decorated_pot", "flower_pot", true)]
    [InlineData("minecraft:skull", "player_head", true)]
    public void KeepsBlockEntityOnlyIfTheBlockCanHoldIt(string id, string block, bool expected) =>
        Assert.Equal(expected, BlockEntityCarriers.Fits(id, block));
}

public class WorldHeightTests
{
    [Fact]
    public void LegacySchematicKeepsWholeBuildInsideWorldHeight()
    {
        // Árbol de 42 bloques copiado a Y = −60 en 1.21: WorldEdit 6 recortaba la región a Y ≥ 0 y lo pegaba aplastado.
        var s = new Schematic(3, 42, 3) { Origin = new Int3(1, 1, 1), WorldOrigin = new Int3(113, -60, -2) };
        var input = new SchematicStudio.SchematicWriter.WriterInput
        {
            Schematic = s, Palette = s.Palette.ToList(), DataVersion = 1343,
            LegacyPalette = s.Palette.Select(_ => new LegacyBlockReverseMapping.LegacyId(0, 0)).ToList(),
        };
        var root = SchematicStudio.SchematicWriter.McEditSchematicWriter.Write(input).Root;
        int low = root.GetInt("WEOriginY"); // WorldEdit 6: WEOrigin = esquina mínima
        Assert.InRange(low, 0, 255);
        Assert.InRange(low + 41, 0, 255);
        Assert.Equal(112, root.GetInt("WEOriginX")); // esquina mínima = 113 − origen 1
    }
}

public class McEditOriginSemanticsTests
{
    [Fact]
    public void WEOriginIsTheMinimumCornerLikeWorldEdit()
    {
        // WorldEdit 6/7 (MCEdit): WEOrigin = esquina mínima; WEOffset = esquina mínima − origen.
        var s = new Schematic(5, 4, 5) { Origin = new Int3(2, 1, 3), WorldOrigin = new Int3(100, 70, -20) };
        var input = new SchematicStudio.SchematicWriter.WriterInput
        {
            Schematic = s, Palette = s.Palette.ToList(), DataVersion = 1343,
            LegacyPalette = s.Palette.Select(_ => new LegacyBlockReverseMapping.LegacyId(0, 0)).ToList(),
        };
        var root = SchematicStudio.SchematicWriter.McEditSchematicWriter.Write(input).Root;
        Assert.Equal((98, 69, -23), (root.GetInt("WEOriginX"), root.GetInt("WEOriginY"), root.GetInt("WEOriginZ")));
        Assert.Equal((-2, -1, -3), (root.GetInt("WEOffsetX"), root.GetInt("WEOffsetY"), root.GetInt("WEOffsetZ")));

        // Sin posición en el mundo la esquina va en (0, 0, 0): WorldEdit 6 ignora WEOffset si falta WEOrigin.
        var s2 = new Schematic(5, 4, 5) { Origin = new Int3(2, 1, 3) };
        var root2 = SchematicStudio.SchematicWriter.McEditSchematicWriter.Write(new SchematicStudio.SchematicWriter.WriterInput
        {
            Schematic = s2, Palette = s2.Palette.ToList(), DataVersion = 1343,
            LegacyPalette = s2.Palette.Select(_ => new LegacyBlockReverseMapping.LegacyId(0, 0)).ToList(),
        }).Root;
        Assert.Equal(0, root2.GetInt("WEOriginY"));
    }
}

public class LegacyExactnessTests
{
    [Theory]
    // Agua y lava fuente: el bloque quieto de 1.12 las representa sin pérdida.
    [InlineData("minecraft:water[level=0]", true)]
    [InlineData("minecraft:lava[level=0]", true)]
    [InlineData("minecraft:water", true)]
    // Agua que corre: se aproxima a la fuente.
    [InlineData("minecraft:water[level=3]", false)]
    // Puertas: cada mitad guarda parte del estado y la otra mitad, el resto.
    [InlineData("minecraft:oak_door[facing=east,half=lower,hinge=left,open=false,powered=false]", true)]
    [InlineData("minecraft:oak_door[facing=east,half=upper,hinge=right,open=false,powered=false]", true)]
    [InlineData("minecraft:bone_block[axis=y]", true)]
    public void ExactFlag(string state, bool expected)
    {
        Assert.True(LegacyBlockReverseMapping.TryMap(BlockState.Parse(state), out _, out var exact));
        Assert.Equal(expected, exact);
    }

    [Fact]
    public void SourceWaterMapsToStillWater()
    {
        Assert.True(LegacyBlockReverseMapping.TryMap(BlockState.Parse("minecraft:water[level=0]"), out var legacy, out _));
        Assert.Equal((9, 0), (legacy.Id, legacy.Data));
    }
}

public class SchemaDefaultsTests
{
    private static readonly BlockSchema Schema = new()
    {
        VersionId = "test",
        Properties = new() { ["minecraft:bone_block"] = new() { ["axis"] = ["x", "y", "z"] }, ["minecraft:stone"] = new() },
        Defaults = new() { ["minecraft:bone_block"] = new() { ["axis"] = "y" }, ["minecraft:stone"] = new() },
    };

    [Fact]
    public void WithDefaults_AddsMissingProperties() =>
        Assert.Equal(BlockState.Parse("minecraft:bone_block[axis=y]"), Schema.WithDefaults(BlockState.Parse("minecraft:bone_block")));

    [Fact]
    public void WithDefaults_KeepsExistingValues() =>
        Assert.Equal(BlockState.Parse("minecraft:bone_block[axis=x]"), Schema.WithDefaults(BlockState.Parse("minecraft:bone_block[axis=x]")));

    [Fact]
    public void WithDefaults_LeavesPropertylessBlocks() =>
        Assert.Equal(BlockState.Parse("minecraft:stone"), Schema.WithDefaults(BlockState.Parse("minecraft:stone")));
}
