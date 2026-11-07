using System.Collections.Concurrent;
using SchematicStudio.Core.Model;

namespace SchematicStudio.Renderer3D.Appearance;

public enum RenderKind : byte
{
    /// <summary>No se dibuja (aire, structure_void, barrera...).</summary>
    Invisible,
    /// <summary>Cubo completo opaco: oculta las caras vecinas.</summary>
    Opaque,
    /// <summary>Cubo completo translúcido (cristal, hojas, hielo...): solo se ocultan caras entre bloques iguales.</summary>
    Transparent,
}

/// <summary>Forma aproximada usada por el modo simplificado.</summary>
public enum RenderShape : byte
{
    Full,
    BottomSlab,
    TopSlab,
    Flat,
    Post,
    Wall,
    Small,
}

public readonly record struct BlockAppearance(RenderKind Kind, RenderShape Shape, float R, float G, float B)
{
    public bool OccludesNeighbours => Kind == RenderKind.Opaque && Shape == RenderShape.Full;
    public uint ToArgb() => 0xFF000000u | ((uint)(R * 255) << 16) | ((uint)(G * 255) << 8) | (uint)(B * 255);
}

/// <summary>
/// Apariencia del modo simplificado: color representativo y forma aproximada por bloque.
/// Los colores son aproximaciones hechas a mano de los bloques más comunes; para el resto se
/// deduce por palabras clave o se genera un color estable a partir del identificador.
/// PENDIENTE (Fase 2): colores medidos a partir de las texturas reales y modelos de bloque.
/// </summary>
public static class BlockAppearanceProvider
{
    private static readonly ConcurrentDictionary<BlockState, BlockAppearance> Cache = new();

    private static readonly Dictionary<string, (int r, int g, int b)> DyeColors = new()
    {
        ["white"] = (233, 236, 236), ["orange"] = (240, 118, 19), ["magenta"] = (189, 68, 179),
        ["light_blue"] = (58, 175, 217), ["yellow"] = (248, 197, 39), ["lime"] = (112, 185, 25),
        ["pink"] = (237, 141, 172), ["gray"] = (62, 68, 71), ["light_gray"] = (142, 142, 134),
        ["cyan"] = (21, 137, 145), ["purple"] = (121, 42, 172), ["blue"] = (53, 57, 157),
        ["brown"] = (114, 71, 40), ["green"] = (84, 109, 27), ["red"] = (161, 39, 34), ["black"] = (20, 21, 25),
    };

    // El orden importa: "light_blue"/"light_gray" deben comprobarse antes que "blue"/"gray".
    private static readonly string[] DyeOrder =
        ["light_blue", "light_gray", "white", "orange", "magenta", "yellow", "lime", "pink", "gray", "cyan", "purple", "blue", "brown", "green", "red", "black"];

    private static readonly Dictionary<string, (int r, int g, int b)> WoodColors = new()
    {
        ["dark_oak"] = (66, 43, 20), ["oak"] = (162, 130, 78), ["spruce"] = (114, 84, 48), ["birch"] = (192, 175, 121),
        ["jungle"] = (160, 115, 80), ["acacia"] = (168, 90, 50), ["mangrove"] = (117, 54, 48), ["cherry"] = (226, 178, 172),
        ["bamboo"] = (193, 173, 80), ["crimson"] = (101, 48, 70), ["warped"] = (43, 104, 99), ["pale_oak"] = (227, 217, 213),
    };

    private static readonly string[] WoodOrder = ["dark_oak", "pale_oak", "oak", "spruce", "birch", "jungle", "acacia", "mangrove", "cherry", "bamboo", "crimson", "warped"];

    private static readonly Dictionary<string, (int r, int g, int b)> Exact = new()
    {
        ["stone"] = (125, 125, 125), ["smooth_stone"] = (158, 158, 158), ["granite"] = (149, 103, 85),
        ["polished_granite"] = (154, 106, 89), ["diorite"] = (188, 188, 188), ["polished_diorite"] = (192, 193, 194),
        ["andesite"] = (136, 136, 136), ["polished_andesite"] = (132, 134, 133), ["cobblestone"] = (122, 122, 122),
        ["mossy_cobblestone"] = (110, 118, 94), ["stone_bricks"] = (122, 121, 122), ["mossy_stone_bricks"] = (115, 121, 105),
        ["deepslate"] = (80, 80, 82), ["cobbled_deepslate"] = (77, 77, 80), ["tuff"] = (108, 109, 102), ["calcite"] = (223, 224, 220),
        ["grass_block"] = (95, 159, 53), ["dirt"] = (134, 96, 67), ["coarse_dirt"] = (119, 85, 59), ["podzol"] = (91, 63, 24),
        ["rooted_dirt"] = (144, 103, 76), ["mud"] = (60, 57, 60), ["mycelium"] = (111, 99, 101), ["dirt_path"] = (148, 121, 65),
        ["farmland"] = (81, 44, 15), ["sand"] = (219, 207, 163), ["red_sand"] = (190, 102, 33), ["gravel"] = (131, 127, 126),
        ["clay"] = (160, 166, 179), ["sandstone"] = (216, 203, 155), ["red_sandstone"] = (186, 99, 29),
        ["bricks"] = (150, 97, 83), ["mud_bricks"] = (137, 103, 79), ["terracotta"] = (152, 94, 67),
        ["obsidian"] = (15, 10, 24), ["crying_obsidian"] = (32, 10, 60), ["bedrock"] = (85, 85, 85),
        ["netherrack"] = (97, 38, 38), ["nether_bricks"] = (44, 21, 26), ["red_nether_bricks"] = (69, 7, 9),
        ["soul_sand"] = (81, 62, 50), ["soul_soil"] = (75, 57, 46), ["basalt"] = (80, 81, 86), ["blackstone"] = (42, 35, 40),
        ["end_stone"] = (219, 222, 158), ["end_stone_bricks"] = (218, 224, 162), ["purpur_block"] = (169, 125, 169),
        ["quartz_block"] = (235, 229, 222), ["smooth_quartz"] = (235, 229, 222), ["prismarine"] = (99, 156, 151),
        ["prismarine_bricks"] = (99, 171, 158), ["dark_prismarine"] = (51, 91, 75), ["sea_lantern"] = (172, 199, 190),
        ["glowstone"] = (171, 131, 84), ["shroomlight"] = (240, 146, 70), ["snow_block"] = (249, 254, 254),
        ["snow"] = (249, 254, 254), ["ice"] = (145, 183, 253), ["packed_ice"] = (141, 180, 250), ["blue_ice"] = (116, 167, 253),
        ["water"] = (63, 118, 228), ["lava"] = (207, 92, 15), ["magma_block"] = (142, 63, 31),
        ["iron_block"] = (220, 220, 220), ["gold_block"] = (246, 208, 61), ["diamond_block"] = (98, 237, 228),
        ["emerald_block"] = (42, 203, 87), ["lapis_block"] = (30, 67, 140), ["redstone_block"] = (175, 24, 5),
        ["coal_block"] = (16, 15, 15), ["netherite_block"] = (66, 61, 63), ["copper_block"] = (192, 107, 79),
        ["amethyst_block"] = (133, 97, 191), ["bookshelf"] = (117, 94, 59), ["hay_block"] = (166, 136, 38),
        ["pumpkin"] = (198, 118, 24), ["carved_pumpkin"] = (198, 118, 24), ["jack_o_lantern"] = (214, 152, 52),
        ["melon"] = (111, 145, 30), ["bone_block"] = (209, 206, 179), ["slime_block"] = (111, 192, 91),
        ["honey_block"] = (251, 185, 52), ["sponge"] = (195, 192, 74), ["tnt"] = (182, 60, 40), ["moss_block"] = (89, 109, 45),
        ["crafting_table"] = (120, 73, 42), ["furnace"] = (110, 110, 110), ["glass"] = (200, 220, 230),
        ["tinted_glass"] = (44, 38, 46), ["cactus"] = (88, 130, 44), ["chest"] = (163, 116, 46), ["barrel"] = (138, 102, 60),
        ["torch"] = (255, 214, 102), ["lantern"] = (226, 168, 78), ["iron_bars"] = (136, 139, 135), ["chain"] = (60, 64, 76),
        ["redstone_wire"] = (190, 20, 10), ["rail"] = (125, 111, 88), ["ladder"] = (124, 98, 61), ["cobweb"] = (228, 233, 234),
        ["note_block"] = (88, 58, 40), ["dried_kelp_block"] = (50, 58, 38), ["nether_wart_block"] = (115, 3, 2),
        ["warped_wart_block"] = (22, 119, 121), ["sculk"] = (12, 30, 36), ["reinforced_deepslate"] = (80, 83, 79),
    };

    private static readonly string[] Invisible =
        ["minecraft:air", "minecraft:cave_air", "minecraft:void_air", "minecraft:structure_void", "minecraft:barrier", "minecraft:light", "minecraft:moving_piston"];

    private static Func<string, (byte R, byte G, byte B)?>? _colorSource;

    /// <summary>
    /// Fuente de colores medidos (base de datos de texturas reales). Si no conoce un bloque,
    /// se usan los colores aproximados integrados.
    /// </summary>
    public static void SetColorSource(Func<string, (byte R, byte G, byte B)?>? source)
    {
        _colorSource = source;
        Cache.Clear();
    }

    public static BlockAppearance Get(BlockState state) => Cache.GetOrAdd(state, Compute);

    private static BlockAppearance Compute(BlockState state)
    {
        if (Invisible.Contains(state.Name))
            return new BlockAppearance(RenderKind.Invisible, RenderShape.Full, 0, 0, 0);

        var path = state.Path;
        var (r, g, b) = _colorSource?.Invoke(state.Name) is { } measured ? (measured.R, measured.G, measured.B) : ColorFor(path);
        var shape = ShapeFor(path, state);
        var kind = IsTransparent(path) ? RenderKind.Transparent : RenderKind.Opaque;
        return new BlockAppearance(kind, shape, r / 255f, g / 255f, b / 255f);
    }

    private static (int r, int g, int b) ColorFor(string path)
    {
        if (Exact.TryGetValue(path, out var exact)) return exact;

        foreach (var dye in DyeOrder)
        {
            if (!path.StartsWith(dye + "_", StringComparison.Ordinal)) continue;
            var c = DyeColors[dye];
            if (path.Contains("terracotta") && !path.Contains("glazed")) return Mix(c, (152, 94, 67), 0.45);
            if (path.Contains("glass")) return Mix(c, (255, 255, 255), 0.35);
            return c;
        }

        foreach (var wood in WoodOrder)
        {
            if (!path.Contains(wood, StringComparison.Ordinal)) continue;
            var c = WoodColors[wood];
            if (path.Contains("leaves")) return (60, 120, 40);
            if (path.EndsWith("_log") || path.EndsWith("_wood") || path.EndsWith("_stem") || path.EndsWith("_hyphae"))
                return Mix(c, (40, 30, 20), 0.35);
            return c;
        }

        if (path.Contains("leaves")) return (60, 120, 40);
        if (path.Contains("deepslate")) return Exact["deepslate"];
        if (path.Contains("blackstone")) return Exact["blackstone"];
        if (path.Contains("cobblestone")) return Exact["cobblestone"];
        if (path.Contains("stone_brick")) return Exact["stone_bricks"];
        if (path.Contains("sandstone")) return path.Contains("red") ? Exact["red_sandstone"] : Exact["sandstone"];
        if (path.Contains("quartz")) return Exact["quartz_block"];
        if (path.Contains("purpur")) return Exact["purpur_block"];
        if (path.Contains("prismarine")) return Exact["prismarine"];
        if (path.Contains("nether_brick")) return Exact["nether_bricks"];
        if (path.Contains("brick")) return Exact["bricks"];
        if (path.Contains("copper")) return path.Contains("oxidized") ? (82, 162, 132) : path.Contains("weathered") ? (108, 153, 110) : path.Contains("exposed") ? (161, 125, 103) : Exact["copper_block"];
        if (path.Contains("granite")) return Exact["granite"];
        if (path.Contains("diorite")) return Exact["diorite"];
        if (path.Contains("andesite")) return Exact["andesite"];
        if (path.Contains("tuff")) return Exact["tuff"];
        if (path.Contains("_ore")) return (130, 130, 130);
        if (path.Contains("glass")) return Exact["glass"];
        if (path.Contains("stone")) return Exact["stone"];
        if (path.Contains("grass") || path.Contains("fern") || path.Contains("vine")) return (88, 140, 52);
        if (path.Contains("torch") || path.Contains("lantern") || path.Contains("lamp")) return Exact["torch"];
        if (path.Contains("rail")) return Exact["rail"];
        if (path.Contains("iron")) return Exact["iron_block"];
        if (path.Contains("gold")) return Exact["gold_block"];

        // Color estable (no aleatorio entre ejecuciones) derivado del identificador.
        uint h = 2166136261;
        foreach (var ch in path) h = (h ^ ch) * 16777619;
        return (90 + (int)(h % 120), 90 + (int)((h >> 8) % 120), 90 + (int)((h >> 16) % 120));
    }

    private static (int, int, int) Mix((int r, int g, int b) a, (int r, int g, int b) b, double t) =>
        ((int)(a.r + (b.r - a.r) * t), (int)(a.g + (b.g - a.g) * t), (int)(a.b + (b.b - a.b) * t));

    private static bool IsTransparent(string path) =>
        path.Contains("glass") || path.Contains("leaves") || path == "ice" || path == "frosted_ice" ||
        path == "water" || path == "slime_block" || path == "honey_block" || path == "spawner" || path.Contains("cobweb");

    private static RenderShape ShapeFor(string path, BlockState state)
    {
        if (path.EndsWith("_slab"))
        {
            return state.Properties.GetValueOrDefault("type") switch
            {
                "top" => RenderShape.TopSlab,
                "double" => RenderShape.Full,
                _ => RenderShape.BottomSlab,
            };
        }
        if (path.EndsWith("carpet") || path.Contains("pressure_plate") || path.EndsWith("rail") || path == "redstone_wire" ||
            path == "lily_pad" || path == "snow" || path.EndsWith("_trapdoor") || path == "repeater" || path == "comparator" ||
            path == "daylight_detector" || path.EndsWith("moss_carpet"))
            return RenderShape.Flat;
        if (path.EndsWith("_wall") && !path.Contains("sign") && !path.Contains("banner") && !path.Contains("torch") && !path.Contains("head") && !path.Contains("skull"))
            return RenderShape.Wall;
        if (path.EndsWith("_fence") || path.EndsWith("fence_gate") || path.EndsWith("_pane") || path == "iron_bars" ||
            path == "chain" || path == "end_rod" || path == "lightning_rod" || path == "bamboo")
            return RenderShape.Post;
        if (path.Contains("torch") || path.Contains("flower") || path.EndsWith("sapling") || path.Contains("mushroom") && !path.EndsWith("block") ||
            path.Contains("button") || path == "lever" || path.Contains("sign") || path.Contains("banner") || path.Contains("head") ||
            path.Contains("skull") || path == "short_grass" || path == "grass" || path == "fern" || path == "dead_bush" ||
            path.Contains("tulip") || path is "poppy" or "dandelion" or "allium" or "azure_bluet" or "blue_orchid" or "oxeye_daisy" or "cornflower" or "lily_of_the_valley" ||
            path is "wheat" or "carrots" or "potatoes" or "beetroots" or "sugar_cane" or "nether_wart" or "cocoa" or "ladder" or "vine" or "tripwire" or "tripwire_hook" ||
            path.Contains("candle") || path == "lantern" || path == "soul_lantern" || path.EndsWith("_coral") || path.EndsWith("coral_fan") || path == "cobweb" || path.EndsWith("_roots"))
            return RenderShape.Small;
        return RenderShape.Full;
    }
}
