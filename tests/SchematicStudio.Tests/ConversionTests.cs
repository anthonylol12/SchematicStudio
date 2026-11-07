using SchematicStudio.BlockMatcher;
using SchematicStudio.ConversionEngine;
using SchematicStudio.Core.Model;
using SchematicStudio.VersionDatabase;

namespace SchematicStudio.Tests;

public class ColorAndShapeTests
{
    [Fact]
    public void DeltaE2000_MatchesPublishedReferencePair()
    {
        // Sharma, Wu y Dalal (2005), pares de prueba 1 y 7.
        Assert.Equal(2.0425, ColorLab.DeltaE2000(new ColorLab(50, 2.6772, -79.7751), new ColorLab(50, 0, -82.7485)), 3);
        Assert.Equal(2.3669, ColorLab.DeltaE2000(new ColorLab(50, 0, 0), new ColorLab(50, -1, 2)), 3);
        Assert.Equal(0, ColorLab.DeltaE2000(ColorLab.FromRgb(240, 118, 19), ColorLab.FromRgb(240, 118, 19)), 6);
    }

    [Fact]
    public void FromRgb_WhiteAndBlack()
    {
        var white = ColorLab.FromRgb(255, 255, 255);
        Assert.Equal(100, white.L, 1);
        Assert.Equal(0, ColorLab.FromRgb(0, 0, 0).L, 1);
    }

    [Theory]
    [InlineData("minecraft:cherry_stairs", ShapeClass.Stairs)]
    [InlineData("minecraft:oak_slab", ShapeClass.Slab)]
    [InlineData("minecraft:sandstone_wall", ShapeClass.Wall)]
    [InlineData("minecraft:oak_wall_sign", ShapeClass.WallSign)]
    [InlineData("minecraft:cherry_hanging_sign", ShapeClass.HangingSign)]
    [InlineData("minecraft:orange_concrete", ShapeClass.FullBlock)]
    [InlineData("minecraft:orange_concrete_powder", ShapeClass.Falling)]
    [InlineData("minecraft:black_stained_glass", ShapeClass.Transparent)]
    [InlineData("minecraft:glass_pane", ShapeClass.Pane)]
    [InlineData("minecraft:campfire", ShapeClass.Functional)]
    [InlineData("minecraft:tube_coral_fan", ShapeClass.Coral)]
    [InlineData("minecraft:wall_torch", ShapeClass.WallTorch)]
    [InlineData("minecraft:pink_petals", ShapeClass.Plant)]
    public void Shape_Classification(string name, ShapeClass expected) => Assert.Equal(expected, BlockShape.Classify(name));

    [Theory]
    [InlineData("minecraft:cherry_planks", BlockSimilarity.Material.Wood)]
    [InlineData("minecraft:stripped_birch_wood", BlockSimilarity.Material.Wood)]
    [InlineData("minecraft:cherry_stairs", BlockSimilarity.Material.Wood)]
    [InlineData("minecraft:nether_bricks", BlockSimilarity.Material.Nether)]
    [InlineData("minecraft:orange_wool", BlockSimilarity.Material.Wool)]
    [InlineData("minecraft:deepslate_tiles", BlockSimilarity.Material.Stone)]
    public void Material_Classification(string name, BlockSimilarity.Material expected) =>
        Assert.Equal(expected, BlockSimilarity.MaterialOf(name));
}

public class VersionDataTests
{
    [Fact]
    public void LegacyVersions_FollowIdRanges()
    {
        var v = LegacyVersions.Create().ToDictionary(x => x.Id);
        Assert.Contains("minecraft:orange_concrete", v["1.12.2"].Blocks);       // 1.12
        Assert.DoesNotContain("minecraft:orange_concrete", v["1.11.2"].Blocks);
        Assert.Contains("minecraft:observer", v["1.11.2"].Blocks);               // 1.11
        Assert.DoesNotContain("minecraft:observer", v["1.10.2"].Blocks);
        Assert.Contains("minecraft:purpur_block", v["1.9.4"].Blocks);            // 1.9
        Assert.DoesNotContain("minecraft:purpur_block", v["1.8.9"].Blocks);
        Assert.Contains("minecraft:granite", v["1.8.9"].Blocks);                 // 1.8
        Assert.Contains("minecraft:orange_bed", v["1.12.2"].Blocks);             // camas de colores (1.12)
        Assert.DoesNotContain("minecraft:orange_bed", v["1.11.2"].Blocks);
        Assert.Contains("minecraft:red_bed", v["1.8.9"].Blocks);               // la cama original (roja)
        Assert.DoesNotContain("minecraft:dirt_path", v["1.8.9"].Blocks);       // grass_path es de 1.9
        Assert.Contains("minecraft:dirt_path", v["1.9.4"].Blocks);
        Assert.DoesNotContain("minecraft:cherry_planks", v["1.12.2"].Blocks);
        Assert.All(v.Values, x => Assert.DoesNotContain(x.Blocks, b => b.StartsWith("schematicstudio:")));
    }

    [Fact]
    public void Renames_NormalizeAndDenormalize()
    {
        Assert.Equal("minecraft:short_grass", BlockRenames.Normalize("minecraft:grass"));
        Assert.Equal("minecraft:iron_chain", BlockRenames.Normalize("minecraft:chain"));
        Assert.Equal("minecraft:dirt_path", BlockRenames.Normalize("minecraft:grass_path"));
        Assert.Equal("minecraft:stone", BlockRenames.Normalize("minecraft:stone"));
        Assert.Equal("minecraft:grass", BlockRenames.NameInVersion("minecraft:short_grass", 3465));       // 1.20.1
        Assert.Equal("minecraft:short_grass", BlockRenames.NameInVersion("minecraft:short_grass", 3700)); // 1.20.4
    }
}

public class BlockSchemaTests
{
    [Fact]
    public void Sanitize_DropsUnknownPropertiesAndFixesInvalidValues()
    {
        var schema = new BlockSchema
        {
            VersionId = "x",
            Properties = new() { ["minecraft:oak_stairs"] = new() { ["facing"] = ["north", "south", "west", "east"], ["half"] = ["top", "bottom"] } },
            Defaults = new() { ["minecraft:oak_stairs"] = new() { ["facing"] = "north", ["half"] = "bottom" } },
        };
        var changes = new List<string>();
        var r = schema.Sanitize(BlockState.Parse("oak_stairs[facing=up,half=top,waterlogged=true]"), changes);
        Assert.Equal("minecraft:oak_stairs[facing=north,half=top]", r.ToString());
        Assert.Equal(2, changes.Count);
        var same = BlockState.Parse("oak_stairs[facing=east,half=top]");
        Assert.Same(same, schema.Sanitize(same));
    }
}

public class VersionConversionTests
{
    private static BlockVisual V(string n, byte r, byte g, byte b, float contrast = 10) =>
        new("minecraft:" + n, r, g, b, contrast, 1, "block/" + n, false);

    /// <summary>Base de datos sintética: versión «nueva» y versión «vieja» con menos bloques.</summary>
    private static (BlockDatabase db, GameVersion newer, GameVersion older) Db()
    {
        string[] common = ["stone", "orange_wool", "white_wool", "red_wool", "oak_planks", "birch_planks", "oak_stairs", "birch_stairs", "short_grass", "oak_leaves"];
        string[] onlyNew = ["orange_concrete", "cherry_planks", "cherry_stairs", "campfire", "pink_petals", "cherry_leaves"];
        static HashSet<string> Set(IEnumerable<string> n) => n.Select(x => "minecraft:" + x).ToHashSet();
        var newer = new GameVersion { Id = "26.3", DataVersion = 5023, IsLegacy = false, Source = "test", Blocks = Set(common.Concat(onlyNew)) };
        var older = new GameVersion { Id = "1.12.2", DataVersion = 1343, IsLegacy = true, Source = "test", Blocks = Set(common) };
        var visuals = new[]
        {
            V("stone", 125, 125, 125), V("orange_wool", 240, 118, 19), V("white_wool", 233, 236, 236), V("red_wool", 161, 39, 34),
            V("oak_planks", 162, 130, 78), V("birch_planks", 192, 175, 121), V("oak_stairs", 162, 130, 78), V("birch_stairs", 192, 175, 121),
            V("short_grass", 82, 107, 50), V("oak_leaves", 67, 96, 26), V("orange_concrete", 224, 97, 1, 2),
            V("cherry_planks", 226, 178, 172), V("cherry_stairs", 226, 178, 172), V("campfire", 90, 60, 40),
            V("pink_petals", 240, 170, 200), V("cherry_leaves", 229, 172, 194),
        }.ToDictionary(v => v.Name);
        return (new BlockDatabase([newer, older], visuals, "test"), newer, older);
    }

    private static Schematic Build(params string[] states)
    {
        var s = new Schematic(states.Length, 1, 1);
        for (int i = 0; i < states.Length; i++) s.SetBlock(i, 0, 0, BlockState.Parse(states[i]));
        return s;
    }

    [Fact]
    public void OrangeConcrete_IsReplacedByClosestOrangeBlock()
    {
        var (db, newer, older) = Db();
        var conv = VersionConversion.Run(Build("orange_concrete", "stone"), newer, older, db);
        var e = conv.Entries.Single(x => x.Original == "minecraft:orange_concrete");
        Assert.Equal(SubstitutionStatus.Replaced, e.Status);
        Assert.Equal("minecraft:orange_wool", e.Replacement);
        Assert.Equal("minecraft:orange_wool", conv.Converted.GetBlock(0, 0, 0).Name);
        Assert.Equal(SubstitutionStatus.Kept, conv.Entries.Single(x => x.Original == "minecraft:stone").Status);
        Assert.Equal("minecraft:stone", conv.Converted.GetBlock(1, 0, 0).Name);
        Assert.Equal(1343, conv.Converted.DataVersion);
    }

    [Fact]
    public void Stairs_KeepShapeAndProperties()
    {
        var (db, newer, older) = Db();
        var conv = VersionConversion.Run(Build("cherry_stairs[facing=east,half=top,shape=straight,waterlogged=true]"), newer, older,
            db, new ConversionOptions { MinSimilarity = 0.3 });
        var result = conv.Converted.GetBlock(0, 0, 0);
        Assert.EndsWith("_stairs", result.Name);
        Assert.Equal("east", result.Properties["facing"]);
        Assert.Equal("top", result.Properties["half"]);
        Assert.False(result.Properties.ContainsKey("waterlogged")); // no existe antes de 1.13
    }

    [Fact]
    public void Replacement_OnlyKeepsPropertiesTheTargetBlockHas()
    {
        var newer = new GameVersion { Id = "n", DataVersion = 5000, IsLegacy = false, Source = "t", Blocks = ["minecraft:deepslate", "minecraft:cracked_stone_bricks"] };
        var older = new GameVersion { Id = "o", DataVersion = 3000, IsLegacy = false, Source = "t", Blocks = ["minecraft:cracked_stone_bricks"] };
        var visuals = new[] { V("deepslate", 80, 80, 82), V("cracked_stone_bricks", 100, 100, 100) }.ToDictionary(v => v.Name);
        var props = new Dictionary<string, HashSet<string>> { ["minecraft:deepslate"] = ["axis"], ["minecraft:cracked_stone_bricks"] = [] };
        var db = new BlockDatabase([newer, older], visuals, "t", props);
        var conv = VersionConversion.Run(Build("deepslate[axis=x]"), newer, older, db, new ConversionOptions { MinSimilarity = 0.1 });
        Assert.Equal("minecraft:cracked_stone_bricks", conv.Converted.GetBlock(0, 0, 0).ToString());
    }

    [Fact]
    public void WaterloggedOnExistingBlock_IsReportedAsAdjusted()
    {
        var (db, newer, older) = Db();
        var conv = VersionConversion.Run(Build("oak_stairs[facing=north,waterlogged=true]"), newer, older, db);
        Assert.Equal(SubstitutionStatus.PropertiesAdjusted, conv.Entries.Single().Status);
        Assert.False(conv.Converted.GetBlock(0, 0, 0).Properties.ContainsKey("waterlogged"));
    }

    [Fact]
    public void NoGoodMatch_IsFlaggedNotSilentlyReplaced()
    {
        var (db, newer, older) = Db();
        var conv = VersionConversion.Run(Build("campfire", "cherry_leaves"), newer, older, db);
        Assert.All(conv.Entries, e => Assert.Equal(SubstitutionStatus.NoEquivalent, e.Status));
        // Se conserva el original en el modelo convertido para que el usuario decida.
        Assert.Equal("minecraft:campfire", conv.Converted.GetBlock(0, 0, 0).Name);
        Assert.Equal(2, conv.Summary().NoEquivalent);
    }

    [Fact]
    public void Threshold_ControlsAutomaticReplacement()
    {
        var (db, newer, older) = Db();
        var strict = VersionConversion.Run(Build("cherry_planks"), newer, older, db, new ConversionOptions { MinSimilarity = 0.99 });
        Assert.Equal(SubstitutionStatus.NoEquivalent, strict.Entries.Single().Status);
        var lax = VersionConversion.Run(Build("cherry_planks"), newer, older, db, new ConversionOptions { MinSimilarity = 0.2 });
        Assert.Equal(SubstitutionStatus.Replaced, lax.Entries.Single().Status);
        Assert.True(older.Contains(lax.Entries.Single().Replacement!));
    }

    [Fact]
    public void CustomRule_TakesPrecedence_AndIsPersisted()
    {
        var (db, newer, older) = Db();
        var rules = new SubstitutionRuleSet();
        rules.Set("minecraft:orange_concrete", "minecraft:red_wool");
        var conv = VersionConversion.Run(Build("orange_concrete"), newer, older, db, new ConversionOptions { Rules = rules });
        Assert.Equal(SubstitutionStatus.Rule, conv.Entries.Single().Status);
        Assert.Equal("minecraft:red_wool", conv.Converted.GetBlock(0, 0, 0).Name);

        var path = Path.Combine(Path.GetTempPath(), "SchematicStudioTests", Guid.NewGuid() + ".json");
        rules.Save(path);
        Assert.Equal("minecraft:red_wool", SubstitutionRuleSet.Load(path).Lookup("minecraft:orange_concrete"));
    }

    [Fact]
    public void RuleToUnavailableBlock_IsIgnoredWithNote()
    {
        var (db, newer, older) = Db();
        var rules = new SubstitutionRuleSet();
        rules.Set("minecraft:orange_concrete", "minecraft:cherry_planks"); // no existe en 1.12.2
        var conv = VersionConversion.Run(Build("orange_concrete"), newer, older, db, new ConversionOptions { Rules = rules });
        var e = conv.Entries.Single();
        Assert.NotEqual(SubstitutionStatus.Rule, e.Status);
        Assert.Contains("no se aplica", e.Note);
    }

    [Fact]
    public void ManualReplacement_UpdatesModelAndCanBeReset()
    {
        var (db, newer, older) = Db();
        var conv = VersionConversion.Run(Build("orange_concrete", "orange_concrete"), newer, older, db);
        var e = conv.Entries.Single();
        conv.SetReplacement(e, "minecraft:white_wool");
        Assert.Equal(SubstitutionStatus.Manual, e.Status);
        Assert.Equal("minecraft:white_wool", conv.Converted.GetBlock(1, 0, 0).Name);
        Assert.Throws<InvalidOperationException>(() => conv.SetReplacement(e, "minecraft:cherry_planks"));
        conv.ResetEntry(e);
        Assert.Equal(SubstitutionStatus.Replaced, e.Status);
        Assert.Equal("minecraft:orange_wool", conv.Converted.GetBlock(1, 0, 0).Name);
    }

    [Fact]
    public void RenamedBlock_IsRenamedNotReplaced()
    {
        var (db, newer, _) = Db();
        var conv = VersionConversion.Run(Build("grass"), newer, newer, db);
        var e = conv.Entries.Single();
        Assert.Equal(SubstitutionStatus.Renamed, e.Status);
        Assert.Equal("minecraft:short_grass", conv.Converted.GetBlock(0, 0, 0).Name);
    }

    [Fact]
    public void Conversion_PreservesDimensionsOffsetsAndEntities()
    {
        var (db, newer, older) = Db();
        var s = Build("orange_concrete", "stone");
        s.Origin = new Int3(5, 6, 7);
        s.BlockEntities.Add(new BlockEntityData(new Int3(1, 0, 0), "minecraft:test", new Core.Nbt.NbtCompound()));
        var c = VersionConversion.Run(s, newer, older, db).Converted;
        Assert.Equal((2, 1, 1), (c.Width, c.Height, c.Length));
        Assert.Equal(new Int3(5, 6, 7), c.Origin);
        Assert.Single(c.BlockEntities);
    }
}

/// <summary>
/// Pruebas con los .jar reales instalados (se omiten si no existen en el equipo).
/// Verifican el ejemplo pedido: un bloque de 26.3 que no existe en 1.12.2.
/// </summary>
public class InstalledGameIntegrationTests
{
    private static readonly Lazy<BlockDatabase?> Db = new(() =>
    {
        var jars = BlockDatabaseBuilder.FindClientJars();
        if (!jars.Any(j => j.EndsWith("26.3.jar"))) return null;
        return BlockDatabaseBuilder.LoadOrBuild();
    });

    [Fact]
    public void Real_26_3_To_1_12_2()
    {
        var db = Db.Value;
        if (db is null) return; // Minecraft 26.3 no instalado en este equipo
        var v26 = db.Find("26.3")!;
        var v112 = db.Find("1.12.2")!;
        Assert.Equal(5023, v26.DataVersion);

        var s = new Schematic(5, 1, 1);
        s.SetBlock(0, 0, 0, BlockState.Parse("orange_concrete"));            // existe en ambas
        s.SetBlock(1, 0, 0, BlockState.Parse("cherry_planks"));              // 1.20
        s.SetBlock(2, 0, 0, BlockState.Parse("copper_block"));               // 1.17
        s.SetBlock(3, 0, 0, BlockState.Parse("mud_brick_stairs[facing=west,half=bottom]")); // 1.19
        s.SetBlock(4, 0, 0, BlockState.Parse("tinted_glass"));               // 1.17
        var conv = VersionConversion.Run(s, v26, v112, db);

        Assert.Equal(SubstitutionStatus.Kept, conv.Entries.Single(e => e.Original == "minecraft:orange_concrete").Status);
        foreach (var p in conv.Converted.Palette.Where(p => !p.IsEmpty))
            Assert.True(v112.Contains(p.Name) || conv.Entries.Any(e => e.NeedsReview && e.Original == p.Name), $"{p.Name} no existe en 1.12.2");

        var stairs = conv.Converted.GetBlock(3, 0, 0);
        if (conv.Entries.Single(e => e.Original == "minecraft:mud_brick_stairs").Replacement is not null)
        {
            Assert.EndsWith("_stairs", stairs.Name);
            Assert.Equal("west", stairs.Properties["facing"]);
        }
        Assert.Contains("glass", conv.Converted.GetBlock(4, 0, 0).Name);
    }

    [Fact]
    public void Real_OfficialReport_RemovesHeadPoweredFor_1_20_1()
    {
        // Error detectado en el juego: «Block minecraft:player_head does not have property 'powered'» en 1.20.1.
        var db = Db.Value;
        if (db?.Find("1.20.1") is not { } v1201 || db.Find("26.3") is not { } v26) return;
        var schema = db.EnsureSchema(v1201, out var error);
        if (schema is null) return; // sin Java instalado en este equipo
        Assert.Null(error);
        Assert.Equal(["rotation"], schema.Properties["minecraft:player_head"].Keys);
        var changes = new List<string>();
        var fixedState = schema.Sanitize(BlockState.Parse("player_head[powered=false,rotation=9]"), changes);
        Assert.Equal("minecraft:player_head[rotation=9]", fixedState.ToString());
        Assert.Single(changes);

        var s = new Schematic(1, 1, 1);
        s.SetBlock(0, 0, 0, BlockState.Parse("player_head[powered=false,rotation=9]"));
        var conv = VersionConversion.Run(s, v26, v1201, db);
        Assert.Equal(SubstitutionStatus.PropertiesAdjusted, conv.Entries.Single().Status);
        Assert.Equal("minecraft:player_head[rotation=9]", conv.Converted.GetBlock(0, 0, 0).ToString());
    }

    [Fact]
    public void Real_AllInstalledVersions_HaveBlocksAndColors()
    {
        var db = Db.Value;
        if (db is null) return;
        Assert.True(db.Visuals.Count > 1000);
        foreach (var v in db.Versions)
        {
            Assert.True(v.Blocks.Count > 300, $"{v.Id}: {v.Blocks.Count} bloques");
            Assert.Contains("minecraft:stone", v.Blocks);
        }
        // Cada versión moderna contiene todos los bloques de la anterior (salvo renombrados, ya normalizados).
        var modern = db.Versions.Where(v => !v.IsLegacy).ToList();
        for (int i = 1; i < modern.Count; i++)
            Assert.Empty(modern[i - 1].Blocks.Except(modern[i].Blocks));
    }
}
