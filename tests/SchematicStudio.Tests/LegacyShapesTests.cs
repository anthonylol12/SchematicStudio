using SchematicStudio.Core.Legacy;
using SchematicStudio.Core.Model;

namespace SchematicStudio.Tests;

/// <summary>Propiedades que 1.12 no guarda y se calculan con los vecinos, como hace el juego.</summary>
public class LegacyShapesTests
{
    private static BlockState B(string s) => BlockState.Parse(s);

    [Fact]
    public void Rails_TakeTheirShapeFromLegacyData()
    {
        Assert.Equal(B("rail[shape=north_east]"), LegacyBlockMapping.Map(66, 9));
        Assert.Equal(B("rail[shape=ascending_south]"), LegacyBlockMapping.Map(66, 5));
        Assert.Equal(B("powered_rail[powered=true,shape=east_west]"), LegacyBlockMapping.Map(27, 9));
        Assert.True(LegacyBlockReverseMapping.TryMap(B("rail[shape=south_west]"), out var id, out var exact));
        Assert.Equal((66, 7), (id.Id, id.Data));
        Assert.True(exact);
    }

    [Theory]
    [InlineData("chest[facing=north,type=single,waterlogged=false]", 54, 2)]
    [InlineData("furnace[facing=north,lit=false]", 61, 2)]
    [InlineData("ladder[facing=north,waterlogged=false]", 65, 2)]
    [InlineData("oak_wall_sign[facing=north,waterlogged=false]", 68, 2)]
    [InlineData("white_wall_banner[facing=north]", 177, 2)]
    [InlineData("red_bed[facing=south,occupied=false,part=foot]", 26, 0)]  // en la cama, 0 sí es válido
    [InlineData("carved_pumpkin[facing=south]", 86, 0)]
    public void Export_UsesTheDataValueThatMinecraft112Keeps(string state, int id, int data)
    {
        // Comprobado en un servidor 1.12.2: el juego cambia data 0 por 2 en los bloques que guardan su orientación como 2–5.
        Assert.True(LegacyBlockReverseMapping.TryMap(B(state), out var legacy, out _));
        Assert.Equal((id, data), (legacy.Id, legacy.Data));
    }

    [Fact]
    public void Fences_Panes_Walls_ConnectLikeTheGame()
    {
        var s = new Schematic(5, 3, 3);
        s.SetBlock(0, 0, 1, B("stone"));
        s.SetBlock(1, 0, 1, B("oak_fence"));
        s.SetBlock(2, 0, 1, B("spruce_fence"));         // las vallas de madera se unen entre sí
        s.SetBlock(3, 0, 1, B("nether_brick_fence"));   // la de ladrillo del Nether, no
        s.SetBlock(1, 0, 0, B("glass"));                // desde 1.13 las vallas también se unen al cristal
        s.SetBlock(1, 1, 1, B("glass_pane"));
        s.SetBlock(2, 1, 1, B("iron_bars"));
        s.SetBlock(0, 2, 2, B("cobblestone_wall"));
        s.SetBlock(1, 2, 2, B("cobblestone_wall"));
        s.SetBlock(2, 2, 2, B("cobblestone_wall"));
        LegacyShapes.Apply(s);

        var fence = s.GetBlock(1, 0, 1);
        Assert.Equal("true", fence.Properties["west"]);   // piedra
        Assert.Equal("true", fence.Properties["east"]);   // valla de abeto
        Assert.Equal("true", fence.Properties["north"]);  // cristal
        Assert.Equal("false", fence.Properties["south"]); // aire
        Assert.Equal("false", s.GetBlock(2, 0, 1).Properties["east"]); // no con la del Nether
        Assert.Equal("true", s.GetBlock(1, 1, 1).Properties["east"]);  // panel con barrotes
        var wall = s.GetBlock(1, 2, 2);
        Assert.Equal(("low", "low", "false"), (wall.Properties["west"], wall.Properties["east"], wall.Properties["up"])); // tramo recto
        Assert.Equal("true", s.GetBlock(0, 2, 2).Properties["up"]); // extremo: con poste

        // Con un bloque encima, los lados del muro son altos.
        var t = new Schematic(3, 2, 1);
        t.SetBlock(0, 0, 0, B("cobblestone_wall")); t.SetBlock(1, 0, 0, B("cobblestone_wall")); t.SetBlock(2, 0, 0, B("cobblestone_wall"));
        t.SetBlock(1, 1, 0, B("stone"));
        LegacyShapes.Apply(t);
        Assert.Equal(("tall", "tall"), (t.GetBlock(1, 0, 0).Properties["west"], t.GetBlock(1, 0, 0).Properties["east"]));
        Assert.Equal("low", t.GetBlock(0, 0, 0).Properties["east"]);
    }

    [Fact]
    public void Stairs_FormCorners()
    {
        // Esquina exterior: escalera mirando al norte con otra detrás mirando al este.
        var s = new Schematic(3, 1, 3);
        s.SetBlock(1, 0, 1, B("oak_stairs[facing=north,half=bottom]"));
        s.SetBlock(1, 0, 0, B("oak_stairs[facing=east,half=bottom]"));
        LegacyShapes.Apply(s);
        Assert.Equal("outer_right", s.GetBlock(1, 0, 1).Properties["shape"]);

        // Esquina interior: delante (al sur) otra escalera mirando al oeste.
        var t = new Schematic(3, 1, 3);
        t.SetBlock(1, 0, 1, B("oak_stairs[facing=north,half=bottom]"));
        t.SetBlock(1, 0, 2, B("oak_stairs[facing=west,half=bottom]"));
        LegacyShapes.Apply(t);
        Assert.Equal("inner_left", t.GetBlock(1, 0, 1).Properties["shape"]);
        Assert.Equal("straight", t.GetBlock(1, 0, 2).Properties["shape"]);
    }

    [Fact]
    public void Redstone_And_DoubleChests()
    {
        var s = new Schematic(4, 1, 3);
        s.SetBlock(0, 0, 1, B("redstone_wire"));
        s.SetBlock(1, 0, 1, B("redstone_wire"));
        s.SetBlock(1, 0, 0, B("redstone_torch"));
        s.SetBlock(2, 0, 2, B("chest[facing=south]"));
        s.SetBlock(3, 0, 2, B("chest[facing=south]"));
        LegacyShapes.Apply(s);
        var wire = s.GetBlock(1, 0, 1);
        Assert.Equal(("side", "side", "none", "none"), (wire.Properties["west"], wire.Properties["north"], wire.Properties["east"], wire.Properties["south"]));
        var end = s.GetBlock(0, 0, 1);
        Assert.Equal(("side", "side"), (end.Properties["east"], end.Properties["west"])); // un solo lado: se prolonga en línea
        // Mirando al sur, la mitad «left» tiene la pareja al oeste (sentido horario).
        Assert.Equal("right", s.GetBlock(2, 0, 2).Properties["type"]);
        Assert.Equal("left", s.GetBlock(3, 0, 2).Properties["type"]);
    }
}
