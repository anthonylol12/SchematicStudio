using SchematicStudio.Core.Model;
using SchematicStudio.Core.Nbt;
using SchematicStudio.TransformEngine;

namespace SchematicStudio.Tests;

public class TransformTests
{
    private static BlockState B(string s) => BlockState.Parse(s);

    /// <summary>Construcción asimétrica 4×3×2 con estados orientados, entidad de bloque y entidad.</summary>
    private static Schematic Sample()
    {
        var s = new Schematic(4, 3, 2) { Origin = new Int3(1, 0, 0), WorldOrigin = new Int3(100, 64, -20), DataVersion = 3465 };
        s.SetBlock(0, 0, 0, B("stone"));
        s.SetBlock(3, 0, 1, B("oak_stairs[facing=north,half=bottom,shape=inner_left,waterlogged=false]"));
        s.SetBlock(1, 1, 0, B("oak_log[axis=x]"));
        s.SetBlock(2, 2, 1, B("oak_sign[rotation=3,waterlogged=false]"));
        s.SetBlock(0, 1, 1, B("oak_fence[east=true,north=false,south=false,west=true,waterlogged=false]"));
        s.SetBlock(1, 0, 1, B("rail[shape=north_east]"));
        s.SetBlock(2, 0, 0, B("chest[facing=east,type=left,waterlogged=false]"));
        s.BlockEntities.Add(new BlockEntityData(new Int3(2, 0, 0), "minecraft:chest", new NbtCompound()));
        var data = new NbtCompound();
        var rot = new NbtList(NbtTagType.Float) { new NbtFloat(0f), new NbtFloat(10f) };
        data["Rotation"] = rot;
        s.Entities.Add(new EntityData(new Double3(0.5, 1, 0.5), "minecraft:armor_stand", data));
        return s;
    }

    private static void AssertSame(Schematic a, Schematic b)
    {
        Assert.Equal((a.Width, a.Height, a.Length), (b.Width, b.Height, b.Length));
        Assert.Equal(a.Origin, b.Origin);
        Assert.Equal(a.WorldOrigin, b.WorldOrigin);
        for (int y = 0; y < a.Height; y++)
        for (int z = 0; z < a.Length; z++)
        for (int x = 0; x < a.Width; x++)
            Assert.Equal(a.GetBlock(x, y, z), b.GetBlock(x, y, z));
        Assert.Equal(a.BlockEntities.Select(e => e.Position), b.BlockEntities.Select(e => e.Position));
        Assert.Equal(a.Entities.Select(e => e.Position), b.Entities.Select(e => e.Position));
    }

    [Fact]
    public void Rotate_FourQuarterTurns_IsIdentity()
    {
        var s = Sample();
        var r = s;
        for (int i = 0; i < 4; i++) r = SchematicTransform.Rotate(r, 1);
        AssertSame(s, r);
        AssertSame(s, SchematicTransform.Rotate(SchematicTransform.Rotate(s, 1), -1));
        AssertSame(SchematicTransform.Rotate(s, 2), SchematicTransform.Rotate(SchematicTransform.Rotate(s, 1), 1));
    }

    [Fact]
    public void Rotate_Clockwise_MovesBlocksStatesEntitiesAndOrigin()
    {
        var s = Sample();
        var r = SchematicTransform.Rotate(s, 1);
        Assert.Equal((2, 3, 4), (r.Width, r.Height, r.Length));
        // (x,z) → (L−1−z, x)
        Assert.Equal(B("stone"), r.GetBlock(1, 0, 0));
        Assert.Equal(B("oak_stairs[facing=east,half=bottom,shape=inner_left,waterlogged=false]"), r.GetBlock(0, 0, 3));
        Assert.Equal(B("oak_log[axis=z]"), r.GetBlock(1, 1, 1));
        Assert.Equal(B("oak_sign[rotation=7,waterlogged=false]"), r.GetBlock(0, 2, 2));
        Assert.Equal(B("oak_fence[south=true,north=true,east=false,west=false,waterlogged=false]"), r.GetBlock(0, 1, 0));
        Assert.Equal(B("rail[shape=south_east]"), r.GetBlock(0, 0, 1));
        Assert.Equal(B("chest[facing=south,type=left,waterlogged=false]"), r.GetBlock(1, 0, 2));
        Assert.Equal(new Int3(1, 0, 2), r.BlockEntities[0].Position);
        Assert.Equal(new Int3(1, 0, 1), r.Origin);
        Assert.Equal(s.WorldOrigin, r.WorldOrigin);
        Assert.Equal(new Double3(1.5, 1, 0.5), r.Entities[0].Position);
        var rot = r.Entities[0].Data.Get<NbtList>("Rotation");
        Assert.Equal(90f, ((NbtFloat)rot[0]).Value);
        Assert.Equal(10f, ((NbtFloat)rot[1]).Value);
        // La entidad original no se modifica.
        Assert.Equal(0f, ((NbtFloat)s.Entities[0].Data.Get<NbtList>("Rotation")[0]).Value);
    }

    [Fact]
    public void Rotate_KeepsOriginOnTheSameBlock()
    {
        var s = Sample();
        s.Origin = new Int3(3, 0, 1); // las escaleras
        for (int k = 1; k < 4; k++)
        {
            var r = SchematicTransform.Rotate(s, k);
            Assert.Equal("minecraft:oak_stairs", r.GetBlock(r.Origin.X, r.Origin.Y, r.Origin.Z).Name);
        }
    }

    [Fact]
    public void Mirror_Twice_IsIdentity_AndSwapsChirality()
    {
        var s = Sample();
        AssertSame(s, SchematicTransform.Mirror(SchematicTransform.Mirror(s, MirrorAxis.X), MirrorAxis.X));
        AssertSame(s, SchematicTransform.Mirror(SchematicTransform.Mirror(s, MirrorAxis.Z), MirrorAxis.Z));

        var m = SchematicTransform.Mirror(s, MirrorAxis.X);
        Assert.Equal(B("oak_stairs[facing=north,half=bottom,shape=inner_right,waterlogged=false]"), m.GetBlock(0, 0, 1));
        Assert.Equal(B("chest[facing=west,type=right,waterlogged=false]"), m.GetBlock(1, 0, 0));
        Assert.Equal(B("oak_sign[rotation=13,waterlogged=false]"), m.GetBlock(1, 2, 1));
        Assert.Equal(B("rail[shape=north_west]"), m.GetBlock(2, 0, 1));
        Assert.Equal(new Int3(2, 0, 0), m.Origin);
        Assert.Equal(new Double3(3.5, 1, 0.5), m.Entities[0].Position);

        var mz = SchematicTransform.Mirror(s, MirrorAxis.Z);
        Assert.Equal(B("oak_stairs[facing=south,half=bottom,shape=inner_right,waterlogged=false]"), mz.GetBlock(3, 0, 0));
        Assert.Equal(B("oak_sign[rotation=5,waterlogged=false]"), mz.GetBlock(2, 2, 0));
        Assert.Equal(B("rail[shape=south_east]"), mz.GetBlock(1, 0, 0));
    }

    [Theory]
    [InlineData("rail[shape=ascending_north]", 1, "rail[shape=ascending_east]")]
    [InlineData("rail[shape=north_south]", 1, "rail[shape=east_west]")]
    [InlineData("rail[shape=east_west]", 2, "rail[shape=east_west]")]
    [InlineData("rail[shape=south_west]", 1, "rail[shape=north_west]")]
    [InlineData("jigsaw[orientation=north_up]", 1, "jigsaw[orientation=east_up]")]
    [InlineData("redstone_wire[east=side,north=up,power=0,south=none,west=none]", 3, "redstone_wire[north=side,west=up,power=0,east=none,south=none]")]
    [InlineData("piston[extended=false,facing=up]", 1, "piston[extended=false,facing=up]")]
    [InlineData("oak_log[axis=y]", 1, "oak_log[axis=y]")]
    public void BlockState_Rotations(string input, int turns, string expected) =>
        Assert.Equal(B(expected), BlockStateTransform.Rotate(B(input), turns));

    [Fact]
    public void Mirror_LeavesAnvilsAsMinecraftDoes()
    {
        // Comprobado en 26.3 con /place template … left_right: el yunque (simétrico) conserva su orientación.
        Assert.Equal(B("anvil[facing=north]"), BlockStateTransform.Mirror(B("anvil[facing=north]"), MirrorAxis.Z));
        Assert.Equal(B("anvil[facing=east]"), BlockStateTransform.Rotate(B("anvil[facing=north]"), 1));
        // Los cofres dobles sí intercambian izquierda y derecha para seguir unidos (Minecraft los separa).
        Assert.Equal(B("chest[facing=south,type=right,waterlogged=false]"), BlockStateTransform.Mirror(B("chest[facing=north,type=left,waterlogged=false]"), MirrorAxis.Z));
    }

    [Fact]
    public void Crop_RemovesEmptySpace_KeepingWorldPosition()
    {
        var s = new Schematic(10, 8, 10) { Origin = new Int3(0, 0, 0), WorldOrigin = new Int3(5, 70, 5) };
        s.SetBlock(3, 2, 4, B("stone"));
        s.SetBlock(5, 4, 6, B("dirt"));
        s.BlockEntities.Add(new BlockEntityData(new Int3(5, 4, 6), "x", new NbtCompound()));
        s.BlockEntities.Add(new BlockEntityData(new Int3(0, 0, 0), "outside", new NbtCompound()));
        var c = SchematicTransform.Crop(s);
        Assert.Equal((3, 3, 3), (c.Width, c.Height, c.Length));
        Assert.Equal(B("stone"), c.GetBlock(0, 0, 0));
        Assert.Equal(B("dirt"), c.GetBlock(2, 2, 2));
        Assert.Equal(new Int3(-3, -2, -4), c.Origin);
        Assert.Single(c.BlockEntities);
        Assert.Equal(new Int3(2, 2, 2), c.BlockEntities[0].Position);
        // El bloque sigue en la misma posición del mundo: mundo = WorldOrigin + (pos − Origin)
        Assert.Equal(new Int3(5, 70, 5) + (new Int3(3, 2, 4) - s.Origin), c.WorldOrigin!.Value + (new Int3(0, 0, 0) - c.Origin));
    }

    [Fact]
    public void BottomCenter_UsesLowestBlock()
    {
        var s = new Schematic(5, 6, 7);
        s.SetBlock(1, 2, 1, B("stone"));
        s.SetBlock(1, 4, 1, B("stone"));
        Assert.Equal(2, SchematicTransform.LowestBlockY(s));
        Assert.Equal(new Int3(2, 2, 3), SchematicTransform.BottomCenter(s));
    }
}
