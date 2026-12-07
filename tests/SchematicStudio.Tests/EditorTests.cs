using SchematicStudio.BlockEditor;
using SchematicStudio.ConversionEngine;
using SchematicStudio.Core.Model;
using SchematicStudio.MaterialLibrary;
using SchematicStudio.VersionDatabase;

namespace SchematicStudio.Tests;

public class EditorTests
{
    private static Schematic Floor(int w = 5, int h = 3, int l = 5)
    {
        var s = new Schematic(w, h, l);
        for (int x = 0; x < w; x++)
        for (int z = 0; z < l; z++)
            s.SetBlock(x, 0, z, BlockState.Parse("stone"));
        s.SetBlock(2, 1, 2, BlockState.Parse("oak_stairs[facing=east,half=bottom]"));
        return s;
    }

    [Fact]
    public void Selection_SingleToggleBoxAndType()
    {
        var s = Floor();
        var sel = new Selection(s.Width, s.Height, s.Length);
        sel.SelectSingle(new Int3(0, 0, 0));
        Assert.Equal(1, sel.Count);
        sel.Toggle(new Int3(1, 0, 0));
        sel.Toggle(new Int3(0, 0, 0));
        Assert.Equal([new Int3(1, 0, 0)], sel.Positions.ToArray());

        sel.SelectBox(s, new Int3(0, 0, 0), new Int3(2, 2, 2), add: false); // la caja incluye aire: solo cuenta bloques
        Assert.Equal(9 + 1, sel.Count);

        sel.SelectWhere(s, b => b.Name == "minecraft:stone", add: false);
        Assert.Equal(25, sel.Count);
        Assert.Equal((new Int3(0, 0, 0), new Int3(4, 0, 4)), sel.Bounds());
    }

    [Fact]
    public void ReplaceDeleteUndoRedo()
    {
        var s = Floor();
        var session = new EditSession(() => s);
        var row = Enumerable.Range(0, 5).Select(x => new Int3(x, 0, 0)).ToList();

        session.Replace(row, _ => BlockState.Parse("orange_wool"), "Reemplazar");
        Assert.All(row, p => Assert.Equal("minecraft:orange_wool", s.GetBlock(p.X, p.Y, p.Z).Name));
        session.Delete([new Int3(2, 1, 2)]);
        Assert.True(s.GetBlock(2, 1, 2).IsAir);
        Assert.Equal(2, session.History.Count);
        Assert.Equal(6, session.ModifiedPositions);

        session.Undo();
        Assert.Equal("minecraft:oak_stairs[facing=east,half=bottom]", s.GetBlock(2, 1, 2).ToString());
        session.Undo();
        Assert.Equal("minecraft:stone", s.GetBlock(0, 0, 0).Name);
        Assert.False(session.CanUndo);
        session.Redo();
        Assert.Equal("minecraft:orange_wool", s.GetBlock(0, 0, 0).Name);
        Assert.True(session.CanRedo);

        // Una nueva edición vacía el «rehacer».
        session.Delete([new Int3(4, 0, 4)]);
        Assert.False(session.CanRedo);
    }

    [Fact]
    public void NoOpEdit_IsNotRecorded()
    {
        var s = Floor();
        var session = new EditSession(() => s);
        Assert.Null(session.Replace([new Int3(0, 0, 0)], b => b, "Nada"));
        Assert.Empty(session.History);
    }

    [Fact]
    public void Replace_CanKeepProperties()
    {
        var s = Floor();
        var session = new EditSession(() => s);
        session.Replace([new Int3(2, 1, 2)], b => new BlockState("minecraft:stone_stairs", b.Properties), "Reemplazar");
        Assert.Equal("minecraft:stone_stairs[facing=east,half=bottom]", s.GetBlock(2, 1, 2).ToString());
    }

    [Fact]
    public void Duplicate_OffsetsAndClipsOutside()
    {
        var s = Floor();
        var session = new EditSession(() => s);
        var op = session.Duplicate([new Int3(2, 1, 2)], new Int3(0, 1, 0), out var clipped);
        Assert.NotNull(op);
        Assert.Equal(0, clipped);
        Assert.Equal("minecraft:oak_stairs[facing=east,half=bottom]", s.GetBlock(2, 2, 2).ToString());

        session.Duplicate([new Int3(2, 2, 2)], new Int3(0, 5, 0), out clipped);
        Assert.Equal(1, clipped); // cae fuera de la construcción
    }

    [Fact]
    public void CopyPaste_UsesMinimumCornerAsAnchor()
    {
        var s = Floor();
        var session = new EditSession(() => s);
        var clip = BlockClipboard.From(s, [new Int3(1, 0, 1), new Int3(2, 1, 2)])!;
        Assert.Equal(new Int3(2, 2, 2), clip.Size);
        session.Paste(clip, new Int3(3, 1, 3), out var clipped);
        Assert.Equal("minecraft:stone", s.GetBlock(3, 1, 3).Name);
        Assert.Equal("minecraft:oak_stairs", s.GetBlock(4, 2, 4).Name);
        Assert.Equal(0, clipped);
    }

    [Fact]
    public void BlockEntities_FollowEditsAndUndo()
    {
        var s = Floor();
        s.SetBlock(0, 1, 0, BlockState.Parse("chest[facing=north]"));
        var items = new Core.Nbt.NbtCompound { ["Items"] = new Core.Nbt.NbtList() };
        s.BlockEntities.Add(new BlockEntityData(new Int3(0, 1, 0), "minecraft:chest", items));
        var session = new EditSession(() => s);

        // Girar el cofre conserva su contenido.
        session.Replace([new Int3(0, 1, 0)], b => b.With("facing", "south"), "Girar");
        Assert.Single(s.BlockEntities);
        // Copiar y pegar lleva el contenido a la nueva posición.
        var clip = BlockClipboard.From(s, [new Int3(0, 1, 0)])!;
        session.Paste(clip, new Int3(4, 1, 4), out _);
        Assert.Equal(2, s.BlockEntities.Count);
        Assert.Contains(s.BlockEntities, b => b.Position == new Int3(4, 1, 4) && b.Data.Contains("Items"));
        // Convertir el cofre en piedra elimina sus datos; deshacer los recupera.
        session.Replace([new Int3(0, 1, 0)], _ => BlockState.Parse("stone"), "Reemplazar");
        Assert.DoesNotContain(s.BlockEntities, b => b.Position == new Int3(0, 1, 0));
        session.Undo();
        Assert.Contains(s.BlockEntities, b => b.Position == new Int3(0, 1, 0) && b.Id == "minecraft:chest");
        session.Undo(); // deshace el pegado
        Assert.Single(s.BlockEntities);
    }

    [Fact]
    public void Applied_ReportsChangesInAppliedDirection()
    {
        var s = Floor();
        var session = new EditSession(() => s);
        var seen = new List<BlockChange>();
        session.Applied += (_, changes) => seen.AddRange(changes);
        session.Delete([new Int3(0, 0, 0)]);
        session.Undo();
        Assert.Equal(BlockState.Air, seen[0].New);
        Assert.Equal("minecraft:stone", seen[1].New.Name);
    }

    [Fact]
    public void ConversionBlockOverrides_SurviveRebuild()
    {
        var older = new GameVersion { Id = "o", DataVersion = 1, IsLegacy = false, Source = "t", Blocks = ["minecraft:stone", "minecraft:orange_wool"] };
        var db = new BlockDatabase([older], new Dictionary<string, BlockVisual>(), null);
        var conv = VersionConversion.Run(Floor(), older, older, db);
        // El editor corrige un bloque de la construcción convertida…
        var session = new EditSession(() => conv.Converted);
        session.Applied += (_, changes) => { foreach (var c in changes) conv.SetBlockOverride(c.Position, c.New); };
        session.Replace([new Int3(0, 0, 0)], _ => BlockState.Parse("orange_wool"), "Corregir");
        // …y la corrección sigue tras regenerar la conversión (p. ej. al cambiar una regla).
        conv.Rebuild();
        Assert.Equal("minecraft:orange_wool", conv.Converted.GetBlock(0, 0, 0).Name);
        Assert.Equal(1, conv.BlockOverrideCount);
        // Deshacer también se respeta tras regenerar.
        session.Undo();
        conv.Rebuild();
        Assert.Equal("minecraft:stone", conv.Converted.GetBlock(0, 0, 0).Name);
    }
    [Fact]
    public void ConversionEntityEdits_SurviveRebuild()
    {
        var older = new GameVersion { Id = "o", DataVersion = 1, IsLegacy = false, Source = "t", Blocks = ["minecraft:stone", "minecraft:chest"] };
        var db = new BlockDatabase([older], new Dictionary<string, BlockVisual>(), null);
        var conv = VersionConversion.Run(Floor(), older, older, db);
        var session = new EditSession(() => conv.Converted);
        session.Applied += (_, changes) => { foreach (var c in changes) conv.SetBlockOverride(c.Position, c.New, c.NewEntity); };
        // Se pega un cofre con contenido sobre la construcción convertida…
        var chest = new BlockEntityData(Int3.Zero, "minecraft:chest", new Core.Nbt.NbtCompound { ["CustomName"] = new Core.Nbt.NbtString("\"Botín\"") });
        var clip = new BlockClipboard(new Int3(1, 1, 1), [(Int3.Zero, BlockState.Parse("chest[facing=north,type=single,waterlogged=false]"), chest)]);
        session.Paste(clip, new Int3(1, 1, 1), out _);
        // …y al regenerar la conversión (cambiar una sustitución o regla) el cofre conserva su contenido.
        conv.Rebuild();
        var be = Assert.Single(conv.Converted.BlockEntities, b => b.Position == new Int3(1, 1, 1));
        Assert.True(be.Data.Contains("CustomName"));
        Assert.Equal(new Int3(1, 1, 1), Assert.Single(conv.EntityOverrides).Key);
    }
}

public class LibraryTests
{
    [Theory]
    [InlineData("minecraft:oak_planks", BlockCategory.Madera)]
    [InlineData("minecraft:stone_bricks", BlockCategory.Piedra)]
    [InlineData("minecraft:glass_pane", BlockCategory.Cristales)]
    [InlineData("minecraft:lantern", BlockCategory.Iluminacion)]
    [InlineData("minecraft:repeater", BlockCategory.Redstone)]
    [InlineData("minecraft:powered_rail", BlockCategory.Transporte)]
    [InlineData("minecraft:diamond_ore", BlockCategory.Minerales)]
    [InlineData("minecraft:poppy", BlockCategory.Naturaleza)]
    [InlineData("minecraft:orange_wool", BlockCategory.Decoracion)]
    [InlineData("minecraft:crafting_table", BlockCategory.Utilidad)]
    public void Categories(string id, BlockCategory expected) => Assert.Equal(expected, BlockLibrary.Categorize(id));

    [Fact]
    public void Library_ExcludesTechnicalBlocks()
    {
        var v = new GameVersion { Id = "x", DataVersion = 1, IsLegacy = false, Source = "t", Blocks = ["minecraft:air", "minecraft:stone", "minecraft:barrier"] };
        var lib = BlockLibrary.For(v, new BlockDatabase([v], new Dictionary<string, BlockVisual>(), null));
        Assert.Equal(["minecraft:stone"], lib.Select(b => b.Id));
    }
}

public class DuplicateHistoryTests
{
    [Fact]
    public void DuplicateIsRecordedAsDuplicateWhenApplied()
    {
        // El historial se refresca con el evento Applied: antes recibía «Pegar …» y se renombraba después.
        var s = new Schematic(6, 2, 2);
        s.SetBlock(0, 0, 0, BlockState.Parse("minecraft:gold_block"));
        var session = new EditSession(() => s);
        string? seen = null;
        session.Applied += (op, _) => seen = op.Description;
        var op = session.Duplicate([new Int3(0, 0, 0)], new Int3(1, 0, 0), out var clipped);
        Assert.NotNull(op);
        Assert.Equal(0, clipped);
        Assert.StartsWith("Duplicar", seen);
        Assert.StartsWith("Duplicar", session.History[0].Description);
        Assert.Equal("minecraft:gold_block", s.GetBlock(1, 0, 0).Name);
        // El número de bloques aparece una sola vez y en singular si es uno.
        Assert.EndsWith("Duplicar ((1, 0, 0)) (1 bloque)".Replace("((1, 0, 0))", $"({new Int3(1, 0, 0)})"), session.History[0].ToString());
    }
}
