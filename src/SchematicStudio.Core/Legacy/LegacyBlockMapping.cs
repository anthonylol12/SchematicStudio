using SchematicStudio.Core.Model;

namespace SchematicStudio.Core.Legacy;

/// <summary>
/// Traducción de IDs numéricos (id:data) de Minecraft ≤ 1.12.2 a estados de bloque modernos.
/// Cubre los bloques vanilla 0–255 con sus variantes de color, madera y piedra, además de la
/// orientación de escaleras, troncos y losas.
/// PENDIENTE (Fase 2): traducción completa de todas las propiedades de estado (puertas, raíles,
/// redstone, camas, cabezas...), que deberá generarse a partir de los datos de la base de versiones.
/// </summary>
public static class LegacyBlockMapping
{
    private static readonly string[] Colors =
    [
        "white", "orange", "magenta", "light_blue", "yellow", "lime", "pink", "gray",
        "light_gray", "cyan", "purple", "blue", "brown", "green", "red", "black",
    ];

    private static readonly string[] Woods = ["oak", "spruce", "birch", "jungle", "acacia", "dark_oak"];
    private static readonly string[] StairFacing = ["east", "west", "south", "north"];

    private static readonly Dictionary<int, string> Simple = new()
    {
        [0] = "air", [2] = "grass_block", [4] = "cobblestone", [7] = "bedrock", [8] = "water", [9] = "water",
        [10] = "lava", [11] = "lava", [13] = "gravel", [14] = "gold_ore", [15] = "iron_ore", [16] = "coal_ore",
        [20] = "glass", [21] = "lapis_ore", [22] = "lapis_block", [23] = "dispenser", [25] = "note_block",
        [26] = "red_bed", [27] = "powered_rail", [28] = "detector_rail", [29] = "sticky_piston", [30] = "cobweb",
        [32] = "dead_bush", [33] = "piston", [34] = "piston_head", [36] = "moving_piston", [37] = "dandelion",
        [39] = "brown_mushroom", [40] = "red_mushroom", [41] = "gold_block", [42] = "iron_block", [45] = "bricks",
        [46] = "tnt", [47] = "bookshelf", [48] = "mossy_cobblestone", [49] = "obsidian", [51] = "fire",
        [52] = "spawner", [54] = "chest", [55] = "redstone_wire", [56] = "diamond_ore", [57] = "diamond_block",
        [58] = "crafting_table", [59] = "wheat", [60] = "farmland", [61] = "furnace", [63] = "oak_sign",
        [64] = "oak_door", [65] = "ladder", [66] = "rail", [68] = "oak_wall_sign", [69] = "lever",
        [70] = "stone_pressure_plate", [71] = "iron_door", [72] = "oak_pressure_plate", [73] = "redstone_ore",
        [77] = "stone_button", [78] = "snow", [79] = "ice", [80] = "snow_block", [81] = "cactus", [82] = "clay",
        [83] = "sugar_cane", [84] = "jukebox", [85] = "oak_fence", [86] = "carved_pumpkin", [87] = "netherrack",
        [88] = "soul_sand", [89] = "glowstone", [90] = "nether_portal", [91] = "jack_o_lantern", [92] = "cake",
        [93] = "repeater", [94] = "repeater", [96] = "oak_trapdoor", [99] = "brown_mushroom_block",
        [100] = "red_mushroom_block", [101] = "iron_bars", [102] = "glass_pane", [103] = "melon",
        [104] = "pumpkin_stem", [105] = "melon_stem", [106] = "vine", [107] = "oak_fence_gate", [110] = "mycelium",
        [111] = "lily_pad", [112] = "nether_bricks", [113] = "nether_brick_fence", [115] = "nether_wart",
        [116] = "enchanting_table", [117] = "brewing_stand", [118] = "cauldron", [119] = "end_portal",
        [120] = "end_portal_frame", [121] = "end_stone", [122] = "dragon_egg", [123] = "redstone_lamp",
        [127] = "cocoa", [129] = "emerald_ore", [130] = "ender_chest", [131] = "tripwire_hook", [132] = "tripwire",
        [133] = "emerald_block", [137] = "command_block", [138] = "beacon", [140] = "flower_pot", [141] = "carrots",
        [142] = "potatoes", [143] = "oak_button", [144] = "skeleton_skull", [146] = "trapped_chest",
        [147] = "light_weighted_pressure_plate", [148] = "heavy_weighted_pressure_plate", [149] = "comparator",
        [150] = "comparator", [151] = "daylight_detector", [152] = "redstone_block", [153] = "nether_quartz_ore",
        [154] = "hopper", [157] = "activator_rail", [158] = "dropper", [165] = "slime_block", [166] = "barrier",
        [167] = "iron_trapdoor", [169] = "sea_lantern", [170] = "hay_block", [172] = "terracotta",
        [173] = "coal_block", [174] = "packed_ice", [176] = "white_banner", [177] = "white_wall_banner",
        [178] = "daylight_detector", [183] = "spruce_fence_gate", [184] = "birch_fence_gate",
        [185] = "jungle_fence_gate", [186] = "dark_oak_fence_gate", [187] = "acacia_fence_gate",
        [188] = "spruce_fence", [189] = "birch_fence", [190] = "jungle_fence", [191] = "dark_oak_fence",
        [192] = "acacia_fence", [193] = "spruce_door", [194] = "birch_door", [195] = "jungle_door",
        [196] = "acacia_door", [197] = "dark_oak_door", [198] = "end_rod", [199] = "chorus_plant",
        [200] = "chorus_flower", [201] = "purpur_block", [206] = "end_stone_bricks", [207] = "beetroots",
        [208] = "dirt_path", [209] = "end_gateway", [210] = "repeating_command_block",
        [211] = "chain_command_block", [212] = "frosted_ice", [213] = "magma_block", [214] = "nether_wart_block",
        [215] = "red_nether_bricks", [217] = "structure_void", [218] = "observer", [255] = "structure_block",
    };

    private static readonly Dictionary<int, string> Stairs = new()
    {
        [53] = "oak_stairs", [67] = "cobblestone_stairs", [108] = "brick_stairs", [109] = "stone_brick_stairs",
        [114] = "nether_brick_stairs", [128] = "sandstone_stairs", [134] = "spruce_stairs", [135] = "birch_stairs",
        [136] = "jungle_stairs", [156] = "quartz_stairs", [163] = "acacia_stairs", [164] = "dark_oak_stairs",
        [180] = "red_sandstone_stairs", [203] = "purpur_stairs",
    };

    private static readonly string[] StoneSlabs =
        ["smooth_stone_slab", "sandstone_slab", "petrified_oak_slab", "cobblestone_slab", "brick_slab", "stone_brick_slab", "nether_brick_slab", "quartz_slab"];

    private static readonly BlockState?[] Cache = new BlockState?[4096 * 16];

    /// <summary>Indica si el par id:data se ha traducido con una correspondencia conocida.</summary>
    public static bool IsKnown(int id, int data) => !Map(id, data).Name.StartsWith("schematicstudio:", StringComparison.Ordinal);

    public static BlockState Map(int id, int data)
    {
        if (id < 0 || id >= 4096) return Unknown(id, data);
        data &= 0xF;
        int key = (id << 4) | data;
        return Cache[key] ??= Create(id, data);
    }

    private static string B(int bit) => bit != 0 ? "true" : "false";

    private static BlockState Unknown(int id, int data) => new($"schematicstudio:legacy_{id}_{data}");

    private static BlockState S(string name, params (string k, string v)[] props) =>
        new(name, props.Select(p => new KeyValuePair<string, string>(p.k, p.v)));

    // Orden de EnumFacing en 1.12: getHorizontal(i) y getFront(i).
    internal static readonly string[] Horizontal = ["south", "west", "north", "east"];
    internal static readonly string[] Front = ["down", "up", "north", "south", "west", "east"];
    internal static readonly string[] DoorFacing = ["east", "south", "west", "north"];

    internal static readonly Dictionary<int, string> Doors = new()
    {
        [64] = "oak_door", [71] = "iron_door", [193] = "spruce_door", [194] = "birch_door",
        [195] = "jungle_door", [196] = "acacia_door", [197] = "dark_oak_door",
    };

    /// <summary>Bloques cuya orientación (2–5 = norte, sur, oeste, este) está en los metadatos.</summary>
    private static readonly Dictionary<int, string> FacingNswe = new()
    {
        [54] = "chest", [146] = "trapped_chest", [130] = "ender_chest", [61] = "furnace", [65] = "ladder",
        [68] = "oak_wall_sign", [177] = "white_wall_banner",
    };

    /// <summary>Bloques orientables en las 6 direcciones (0–5 = abajo, arriba, norte, sur, oeste, este).</summary>
    private static readonly Dictionary<int, string> Facing6 = new()
    {
        [23] = "dispenser", [158] = "dropper", [218] = "observer", [198] = "end_rod", [154] = "hopper",
        [33] = "piston", [29] = "sticky_piston",
    };

    private static readonly Dictionary<int, string> FenceGates = new()
    {
        [107] = "oak_fence_gate", [183] = "spruce_fence_gate", [184] = "birch_fence_gate", [185] = "jungle_fence_gate",
        [186] = "dark_oak_fence_gate", [187] = "acacia_fence_gate",
    };

    private static readonly string[] RailShapes =
        ["north_south", "east_west", "ascending_east", "ascending_west", "ascending_north", "ascending_south", "south_east", "south_west", "north_west", "north_east"];

    private static BlockState Create(int id, int data)
    {
        if (Stairs.TryGetValue(id, out var stair))
            return S(stair, ("facing", StairFacing[data & 3]), ("half", (data & 4) != 0 ? "top" : "bottom"));

        // Puertas: la mitad inferior guarda orientación y si está abierta; la superior, bisagra y energía.
        if (Doors.TryGetValue(id, out var door))
        {
            return (data & 8) != 0
                ? S(door, ("half", "upper"), ("hinge", (data & 1) != 0 ? "right" : "left"), ("powered", (data & 2) != 0 ? "true" : "false"))
                : S(door, ("facing", DoorFacing[data & 3]), ("half", "lower"), ("open", (data & 4) != 0 ? "true" : "false"));
        }
        if (FacingNswe.TryGetValue(id, out var nswe))
            return S(nswe, ("facing", Front[Math.Clamp(data & 7, 2, 5)]));
        if (id == 62)
            return S("furnace", ("facing", Front[Math.Clamp(data & 7, 2, 5)]), ("lit", "true"));
        if (Facing6.TryGetValue(id, out var six))
        {
            int f = data & 7;
            if (f > 5) f = 0;
            if (id == 154 && f == 1) f = 0; // la tolva no puede mirar hacia arriba
            if (id is 33 or 29) return S(six, ("extended", (data & 8) != 0 ? "true" : "false"), ("facing", Front[f]));
            return S(six, ("facing", Front[f]));
        }
        if (FenceGates.TryGetValue(id, out var gate))
            return S(gate, ("facing", Horizontal[data & 3]), ("open", (data & 4) != 0 ? "true" : "false"));

        switch (id)
        {
            // Raíles: la forma va en data (0–9; en los de energía/detector/activador 0–5 y el bit 8 = activo).
            case 66 when data <= 9:
                return S("rail", ("shape", RailShapes[data]));
            case 27 or 28 or 157 when (data & 7) <= 5:
                return S(id == 27 ? "powered_rail" : id == 28 ? "detector_rail" : "activator_rail",
                    ("powered", (data & 8) != 0 ? "true" : "false"), ("shape", RailShapes[data & 7]));
            case 26:
                return S("red_bed", ("facing", Horizontal[data & 3]), ("part", (data & 8) != 0 ? "head" : "foot"));
            case 86: return S("carved_pumpkin", ("facing", Horizontal[data & 3]));
            case 91: return S("jack_o_lantern", ("facing", Horizontal[data & 3]));
            case 93:
            case 94:
                return S("repeater", ("delay", ((data >> 2) + 1).ToString()), ("facing", Horizontal[data & 3]), ("powered", id == 94 ? "true" : "false"));
            case 149:
            case 150:
                return S("comparator", ("facing", Horizontal[data & 3]), ("mode", (data & 4) != 0 ? "subtract" : "compare"), ("powered", id == 150 ? "true" : "false"));
            case 120: return S("end_portal_frame", ("eye", (data & 4) != 0 ? "true" : "false"), ("facing", Horizontal[data & 3]));
            case 1:
                return S(data switch
                {
                    1 => "granite", 2 => "polished_granite", 3 => "diorite", 4 => "polished_diorite",
                    5 => "andesite", 6 => "polished_andesite", _ => "stone",
                });
            case 3: return S(data switch { 1 => "coarse_dirt", 2 => "podzol", _ => "dirt" });
            case 5: return S(Woods[Math.Min(data, 5)] + "_planks");
            case 6: return S(Woods[Math.Min(data & 7, 5)] + "_sapling");
            case 12: return S(data == 1 ? "red_sand" : "sand");
            case 17: return Log(Woods[data & 3], data);
            case 162: return Log(Woods[4 + Math.Min(data & 3, 1)], data);
            case 18: return S(Woods[data & 3] + "_leaves", ("persistent", "true"));
            case 161: return S(Woods[4 + Math.Min(data & 3, 1)] + "_leaves", ("persistent", "true"));
            case 19: return S(data == 1 ? "wet_sponge" : "sponge");
            case 24: return S(data switch { 1 => "chiseled_sandstone", 2 => "cut_sandstone", _ => "sandstone" });
            case 179: return S(data switch { 1 => "chiseled_red_sandstone", 2 => "cut_red_sandstone", _ => "red_sandstone" });
            case 31: return S(data switch { 0 => "dead_bush", 2 => "fern", _ => "short_grass" });
            case 35: return S(Colors[data] + "_wool");
            case 38:
                return S(data switch
                {
                    1 => "blue_orchid", 2 => "allium", 3 => "azure_bluet", 4 => "red_tulip", 5 => "orange_tulip",
                    6 => "white_tulip", 7 => "pink_tulip", 8 => "oxeye_daisy", _ => "poppy",
                });
            case 43: return S(StoneSlabs[data & 7], ("type", "double"));
            case 44: return S(StoneSlabs[data & 7], ("type", (data & 8) != 0 ? "top" : "bottom"));
            case 125: return S(Woods[Math.Min(data & 7, 5)] + "_slab", ("type", "double"));
            case 126: return S(Woods[Math.Min(data & 7, 5)] + "_slab", ("type", (data & 8) != 0 ? "top" : "bottom"));
            case 181: return S("red_sandstone_slab", ("type", "double"));
            case 182: return S("red_sandstone_slab", ("type", (data & 8) != 0 ? "top" : "bottom"));
            case 204: return S("purpur_slab", ("type", "double"));
            case 205: return S("purpur_slab", ("type", (data & 8) != 0 ? "top" : "bottom"));
            case 50:
                return data is >= 1 and <= 4
                    ? S("wall_torch", ("facing", StairFacing[data - 1]))
                    : S("torch");
            case 75:
            case 76:
                var lit = id == 76 ? "true" : "false";
                return data is >= 1 and <= 4
                    ? S("redstone_wall_torch", ("facing", StairFacing[data - 1]), ("lit", lit))
                    : S("redstone_torch", ("lit", lit));
            case 62: return S("furnace", ("lit", "true"));
            case 74: return S("redstone_ore", ("lit", "true"));
            case 124: return S("redstone_lamp", ("lit", "true"));
            case 95: return S(Colors[data] + "_stained_glass");
            case 160: return S(Colors[data] + "_stained_glass_pane");
            case 159: return S(Colors[data] + "_terracotta");
            case 171: return S(Colors[data] + "_carpet");
            case 251: return S(Colors[data] + "_concrete");
            case 252: return S(Colors[data] + "_concrete_powder");
            case >= 219 and <= 234: return S(Colors[id - 219] + "_shulker_box", ("facing", Front[Math.Min(data & 7, 5)]));
            case >= 235 and <= 250: return S(Colors[id - 235] + "_glazed_terracotta", ("facing", Horizontal[data & 3]));

            // Bloques que se pegan a una cara (orden de BlockButton / BlockLever de 1.12 y tabla de la conversión de 1.13).
            case 77:
            case 143:
            {
                var (face, facing) = (data & 7) switch
                {
                    0 => ("ceiling", "north"), 1 => ("wall", "east"), 2 => ("wall", "west"),
                    3 => ("wall", "south"), 4 => ("wall", "north"), _ => ("floor", "north"),
                };
                return S(id == 77 ? "stone_button" : "oak_button", ("face", face), ("facing", facing), ("powered", (data & 8) != 0 ? "true" : "false"));
            }
            case 69:
            {
                var (face, facing) = (data & 7) switch
                {
                    0 => ("ceiling", "west"), 1 => ("wall", "east"), 2 => ("wall", "west"), 3 => ("wall", "south"),
                    4 => ("wall", "north"), 5 => ("floor", "north"), 6 => ("floor", "west"), _ => ("ceiling", "north"),
                };
                return S("lever", ("face", face), ("facing", facing), ("powered", (data & 8) != 0 ? "true" : "false"));
            }
            case 96:
            case 167:
                return S(id == 96 ? "oak_trapdoor" : "iron_trapdoor",
                    ("facing", (data & 3) switch { 0 => "north", 1 => "south", 2 => "west", _ => "east" }),
                    ("half", (data & 8) != 0 ? "top" : "bottom"), ("open", (data & 4) != 0 ? "true" : "false"));
            case 106:
                return S("vine", ("east", B(data & 8)), ("north", B(data & 4)), ("south", B(data & 1)), ("west", B(data & 2)));
            case 127: return S("cocoa", ("age", Math.Min((data >> 2) & 3, 2).ToString()), ("facing", Horizontal[data & 3]));
            case 131:
                return S("tripwire_hook", ("attached", B(data & 4)), ("facing", Horizontal[data & 3]), ("powered", B(data & 8)));
            case 63: return S("oak_sign", ("rotation", data.ToString()));
            case 176: return S("white_banner", ("rotation", data.ToString()));
            case 144 when (data & 7) is >= 2 and <= 5: return S("skeleton_wall_skull", ("facing", Front[data & 7]));
            case 78: return S("snow", ("layers", ((data & 7) + 1).ToString()));
            case 92: return S("cake", ("bites", Math.Min(data, 6).ToString()));
            case 59: return S("wheat", ("age", (data & 7).ToString()));
            case 141: return S("carrots", ("age", (data & 7).ToString()));
            case 142: return S("potatoes", ("age", (data & 7).ToString()));
            case 207: return S("beetroots", ("age", (data & 3).ToString()));
            case 115: return S("nether_wart", ("age", (data & 3).ToString()));
            case 104: return S("pumpkin_stem", ("age", (data & 7).ToString()));
            case 105: return S("melon_stem", ("age", (data & 7).ToString()));
            case 60: return S("farmland", ("moisture", (data & 7).ToString()));
            case 170: return S("hay_block", ("axis", (data >> 2) switch { 1 => "x", 2 => "z", _ => "y" }));
            case 97:
                return S(data switch
                {
                    1 => "infested_cobblestone", 2 => "infested_stone_bricks", 3 => "infested_mossy_stone_bricks",
                    4 => "infested_cracked_stone_bricks", 5 => "infested_chiseled_stone_bricks", _ => "infested_stone",
                });
            case 98: return S(data switch { 1 => "mossy_stone_bricks", 2 => "cracked_stone_bricks", 3 => "chiseled_stone_bricks", _ => "stone_bricks" });
            case 139: return S(data == 1 ? "mossy_cobblestone_wall" : "cobblestone_wall");
            case 145: return S((data >> 2) switch { 1 => "chipped_anvil", 2 => "damaged_anvil", _ => "anvil" }, ("facing", Horizontal[data & 3]));
            case 155:
                return data switch
                {
                    1 => S("chiseled_quartz_block"),
                    2 => S("quartz_pillar", ("axis", "y")),
                    3 => S("quartz_pillar", ("axis", "x")),
                    4 => S("quartz_pillar", ("axis", "z")),
                    _ => S("quartz_block"),
                };
            case 168: return S(data switch { 1 => "prismarine_bricks", 2 => "dark_prismarine", _ => "prismarine" });
            case 175:
                if ((data & 8) != 0) return S("tall_grass", ("half", "upper")); // la mitad superior no guarda la especie
                return S(data switch { 1 => "lilac", 2 => "tall_grass", 3 => "large_fern", 4 => "rose_bush", 5 => "peony", _ => "sunflower" }, ("half", "lower"));
            case 202: return S("purpur_pillar", ("axis", (data >> 2) switch { 1 => "x", 2 => "z", _ => "y" }));
            case 216: return S("bone_block", ("axis", (data >> 2) switch { 1 => "x", 2 => "z", _ => "y" }));
        }

        return Simple.TryGetValue(id, out var simple) ? S(simple) : Unknown(id, data);
    }

    private static BlockState Log(string wood, int data)
    {
        int axis = (data >> 2) & 3;
        if (axis == 3) return S(wood + "_wood", ("axis", "y"));
        return S(wood + "_log", ("axis", axis switch { 1 => "x", 2 => "z", _ => "y" }));
    }
}
