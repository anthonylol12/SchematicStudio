using SchematicStudio.Core.Model;
using SchematicStudio.Core.Nbt;
using SchematicStudio.ProjectManager;

namespace SchematicStudio.Tests;

public class ProjectTests
{
    private static string TempPath() =>
        Path.Combine(Path.GetTempPath(), "SchematicStudioTests", "proj_" + Guid.NewGuid().ToString("N") + ProjectFile.Extension);

    private static Schematic Sample(int dataVersion)
    {
        var s = new Schematic(5, 4, 3)
        {
            Origin = new Int3(2, -1, 1), WorldOrigin = new Int3(-100, 70, 250), DataVersion = dataVersion,
            VersionHint = dataVersion == 0 ? "1.12.2 (IDs numéricos legacy)" : null,
            SourceFormat = SchematicFormat.McEdit, SourcePath = @"C:\x\casa.schematic", Name = "casa", Author = "yo",
        };
        s.SetBlock(0, 0, 0, BlockState.Parse("stone"));
        s.SetBlock(4, 3, 2, BlockState.Parse("oak_stairs[facing=east,half=top,shape=outer_left,waterlogged=false]"));
        s.SetBlock(1, 1, 1, BlockState.Parse("structure_void"));
        s.SetBlock(2, 0, 2, BlockState.Parse("chest[facing=north,type=single,waterlogged=false]"));
        s.BlockEntities.Add(new BlockEntityData(new Int3(2, 0, 2), "minecraft:chest", new NbtCompound { ["CustomName"] = new NbtString("\"Tesoro\"") }));
        s.Entities.Add(new EntityData(new Double3(1.5, 1, 0.5), "minecraft:armor_stand", new NbtCompound { ["Invisible"] = new NbtByte(1) }));
        return s;
    }

    [Theory]
    [InlineData(5023)]
    [InlineData(3465)]
    [InlineData(0)]
    public void Project_RoundTripsModelAndInfo(int dataVersion)
    {
        var s = Sample(dataVersion);
        var info = new ProjectInfo
        {
            SourcePath = s.SourcePath, SourceFormat = s.SourceFormat, DataVersion = s.DataVersion, VersionHint = s.VersionHint,
            Name = s.Name, Author = s.Author, ImportedOrigin = [0, 0, 0], DisplayMode = 1,
            Conversion = new ConversionState
            {
                SourceVersion = "26.3", TargetVersion = "1.12.2", MinSimilarity = 0.55,
                ManualChoices = [new ManualChoice("minecraft:cherry_planks", "minecraft:red_wool")],
                BlockOverrides = [new BlockOverrideData(1, 2, 0, "minecraft:gold_block")],
            },
        };
        var path = TempPath();
        ProjectFile.Save(path, s, info);
        ProjectFile.Save(path, s, info); // segunda vez: deja la anterior como .bak
        Assert.True(File.Exists(path + ".bak"));
        Assert.False(File.Exists(path + ".tmp"));

        var (m, i) = ProjectFile.Load(path);
        Assert.Equal((5, 4, 3), (m.Width, m.Height, m.Length));
        for (int y = 0; y < 4; y++)
        for (int z = 0; z < 3; z++)
        for (int x = 0; x < 5; x++)
            Assert.Equal(s.GetBlock(x, y, z), m.GetBlock(x, y, z));
        Assert.Equal(s.Origin, m.Origin);
        Assert.Equal(s.WorldOrigin, m.WorldOrigin);
        Assert.Equal(dataVersion, m.DataVersion);
        Assert.Equal(s.VersionHint, m.VersionHint);
        Assert.Equal(SchematicFormat.McEdit, m.SourceFormat);
        Assert.Equal("casa", m.Name);
        var be = Assert.Single(m.BlockEntities);
        Assert.Equal(new Int3(2, 0, 2), be.Position);
        Assert.True(be.Data.Contains("CustomName"));
        Assert.Equal(new Double3(1.5, 1, 0.5), Assert.Single(m.Entities).Position);

        Assert.Equal(1, i.DisplayMode);
        Assert.Equal("1.12.2", i.Conversion!.TargetVersion);
        Assert.Equal(0.55, i.Conversion.MinSimilarity);
        Assert.Equal("minecraft:red_wool", Assert.Single(i.Conversion.ManualChoices).Replacement);
        Assert.Equal("minecraft:gold_block", Assert.Single(i.Conversion.BlockOverrides).State);
    }

    [Fact]
    public void Validator_ReportsUnknownBlocksAndBadEntities()
    {
        var v = new VersionDatabase.GameVersion
        {
            Id = "1.20.1", DataVersion = 3465, IsLegacy = false, Source = "test",
            Blocks = new HashSet<string> { "minecraft:stone", "minecraft:chest" },
        };
        var db = new VersionDatabase.BlockDatabase([v], new Dictionary<string, VersionDatabase.BlockVisual>(), null);
        var s = new Schematic(3, 2, 3) { DataVersion = 3465, SourceFormat = SchematicFormat.SpongeV2 };
        s.SetBlock(0, 0, 0, BlockState.Parse("stone"));
        s.SetBlock(1, 0, 0, BlockState.Parse("cherry_planks"));
        s.SetBlock(2, 0, 0, BlockState.Parse("chest[facing=north,type=single,waterlogged=false]"));
        s.BlockEntities.Add(new BlockEntityData(new Int3(2, 0, 0), "minecraft:chest", new NbtCompound()));
        s.BlockEntities.Add(new BlockEntityData(new Int3(9, 0, 0), "minecraft:chest", new NbtCompound()));
        s.BlockEntities.Add(new BlockEntityData(new Int3(1, 1, 1), "minecraft:sign", new NbtCompound()));
        var imported = new SchematicReader.ImportResult(s, Core.Analysis.SchematicAnalyzer.Analyze(s), [], NbtCompression.GZip, 1, TimeSpan.Zero);

        var report = FormatConverter.SchematicValidator.Validate(imported, db, "x.schem");
        Assert.False(report.IsValid);
        Assert.Contains(report.Errors, e => e.Contains("cherry_planks") && e.Contains("1.20.1"));
        Assert.Contains(report.Errors, e => e.Contains("fuera de la construcción"));
        Assert.Contains(report.Warnings, w => w.Contains("sobre aire"));
        Assert.DoesNotContain(report.Errors, e => e.Contains("minecraft:stone"));
    }

    [Fact]
    public void Project_KeepsUndoRedoHistory_WithBlockEntities()
    {
        var s = Sample(3465);
        var edit = new BlockEditor.EditSession(() => s);
        edit.Apply("Piedra", [(new Int3(0, 1, 0), BlockState.Parse("stone"))]);
        edit.Delete([new Int3(2, 0, 2)]);                       // borra el cofre (con su contenido)
        edit.Apply("Oro", [(new Int3(1, 0, 0), BlockState.Parse("gold_block"))]);
        edit.Undo();                                            // «Oro» queda para rehacer
        var path = TempPath();
        ProjectFile.Save(path, s, new ProjectInfo { DataVersion = 3465 }, new ProjectHistory(edit.History, edit.RedoStack));

        var (m, _, history) = ProjectFile.LoadWithHistory(path);
        Assert.Equal(["Piedra", "Borrar"], history.Undo.Select(o => o.Description));
        Assert.Equal("Oro", Assert.Single(history.Redo).Description);
        var restored = new BlockEditor.EditSession(() => m);
        restored.Restore(history.Undo, history.Redo);

        Assert.Empty(m.BlockEntities);
        restored.Undo();                                        // deshace «Borrar»: vuelve el cofre con su nombre
        Assert.Equal("minecraft:chest", m.GetBlock(2, 0, 2).Name);
        Assert.True(Assert.Single(m.BlockEntities).Data.Contains("CustomName"));
        restored.Undo();
        Assert.True(m.GetBlock(0, 1, 0).IsAir);
        restored.Redo(); restored.Redo(); restored.Redo();      // y se puede rehacer hasta «Oro»
        Assert.Equal("minecraft:gold_block", m.GetBlock(1, 0, 0).Name);
        Assert.False(restored.CanRedo);
    }

    [Fact]
    public void Project_KeepsConvertedEntityEditsAndUndoableTransforms()
    {
        var s = Sample(3465);
        var before = new Schematic(2, 1, 2) { DataVersion = 3465 };
        before.SetBlock(1, 0, 1, BlockState.Parse("gold_block"));
        var steps = new List<(Schematic, string)> { (before, "Rotado 90° horario") };
        var overrides = new Dictionary<Int3, BlockEntityData?>
        {
            [new Int3(2, 0, 2)] = new BlockEntityData(new Int3(2, 0, 2), "minecraft:chest", new NbtCompound { ["CustomName"] = new NbtString("\"Botín\"") }),
            [new Int3(0, 0, 0)] = null, // bloque cuya entidad se quitó
        };
        var path = TempPath();
        ProjectFile.Save(path, s, new ProjectInfo { DataVersion = 3465 }, null, overrides, steps);

        var c = ProjectFile.LoadFull(path);
        Assert.Equal(2, c.EntityOverrides.Count);
        Assert.True(c.EntityOverrides[new Int3(2, 0, 2)]!.Data.Contains("CustomName"));
        Assert.Null(c.EntityOverrides[new Int3(0, 0, 0)]);
        var (model, description) = Assert.Single(c.TransformSteps);
        Assert.Equal("Rotado 90° horario", description);
        Assert.Equal((2, 1, 2), (model.Width, model.Height, model.Length));
        Assert.Equal("minecraft:gold_block", model.GetBlock(1, 0, 1).Name);
    }

    [Fact]
    public void Load_RejectsNonProjects()
    {
        var path = TempPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "no es un zip");
        Assert.ThrowsAny<Exception>(() => ProjectFile.Load(path));
    }
}
