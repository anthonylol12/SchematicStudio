namespace SchematicStudio.BlockMatcher;

/// <summary>Familia de forma/función de un bloque. Una sustitución solo se propone dentro de la misma familia.</summary>
public enum ShapeClass
{
    FullBlock,
    Transparent,
    Leaves,
    Stairs,
    Slab,
    Wall,
    Fence,
    FenceGate,
    Pane,
    Door,
    Trapdoor,
    Carpet,
    PressurePlate,
    Button,
    Sign,
    WallSign,
    HangingSign,
    Banner,
    WallBanner,
    Bed,
    Torch,
    WallTorch,
    Plant,
    /// <summary>Coral y abanicos de coral (necesitan agua; solo se sustituyen entre sí).</summary>
    Coral,
    Falling,
    Liquid,
    Functional,
    Technical,
    Other,
}

public static class BlockShape
{
    private static readonly HashSet<string> FunctionalBlocks =
    [
        "chest", "trapped_chest", "ender_chest", "barrel", "furnace", "blast_furnace", "smoker", "crafting_table",
        "dispenser", "dropper", "hopper", "observer", "piston", "sticky_piston", "note_block", "jukebox", "beacon",
        "enchanting_table", "anvil", "chipped_anvil", "damaged_anvil", "brewing_stand", "cauldron", "lectern",
        "loom", "cartography_table", "fletching_table", "smithing_table", "stonecutter", "grindstone", "composter",
        "bell", "lodestone", "respawn_anchor", "spawner", "trial_spawner", "vault", "crafter", "tnt", "target",
        "daylight_detector", "redstone_lamp", "comparator", "repeater", "lever", "tripwire_hook", "beehive", "bee_nest",
        "conduit", "end_portal_frame", "dragon_egg", "sculk_sensor", "calibrated_sculk_sensor", "sculk_shrieker",
        "sculk_catalyst", "decorated_pot", "chiseled_bookshelf", "redstone_wire", "slime_block", "honey_block",
    ];

    private static readonly HashSet<string> TechnicalBlocks =
    [
        "air", "cave_air", "void_air", "structure_void", "barrier", "light", "moving_piston", "piston_head",
        "command_block", "chain_command_block", "repeating_command_block", "structure_block", "jigsaw", "test_block",
        "test_instance_block", "end_portal", "end_gateway", "nether_portal", "fire", "soul_fire", "bedrock",
    ];

    private static readonly HashSet<string> FallingBlocks =
        ["sand", "red_sand", "gravel", "suspicious_sand", "suspicious_gravel", "scaffolding", "pointed_dripstone"];

    public static ShapeClass Classify(string name)
    {
        var p = name.Contains(':') ? name[(name.IndexOf(':') + 1)..] : name;
        if (TechnicalBlocks.Contains(p)) return ShapeClass.Technical;
        if (p is "water" or "lava" or "bubble_column") return ShapeClass.Liquid;
        if (FunctionalBlocks.Contains(p) || p.EndsWith("shulker_box") || p.EndsWith("_rail") || p == "rail" ||
            p.EndsWith("_cauldron") || p.EndsWith("_campfire") || p == "campfire" || p.EndsWith("copper_bulb") || p.EndsWith("_golem_statue"))
            return ShapeClass.Functional;
        if (FallingBlocks.Contains(p) || p.EndsWith("concrete_powder")) return ShapeClass.Falling;
        if (p.EndsWith("_stairs")) return ShapeClass.Stairs;
        if (p.EndsWith("_slab")) return ShapeClass.Slab;
        if (p.EndsWith("_wall_hanging_sign") || p.EndsWith("_hanging_sign")) return ShapeClass.HangingSign;
        if (p.EndsWith("_wall_sign")) return ShapeClass.WallSign;
        if (p.EndsWith("_sign")) return ShapeClass.Sign;
        if (p.EndsWith("_wall_banner")) return ShapeClass.WallBanner;
        if (p.EndsWith("_banner")) return ShapeClass.Banner;
        if (p.EndsWith("wall_torch")) return ShapeClass.WallTorch;
        if (p.EndsWith("torch")) return ShapeClass.Torch;
        if (p.EndsWith("_wall")) return ShapeClass.Wall;
        if (p.EndsWith("_fence_gate")) return ShapeClass.FenceGate;
        if (p.EndsWith("_fence")) return ShapeClass.Fence;
        if (p.EndsWith("_pane") || p == "iron_bars" || p.EndsWith("_bars")) return ShapeClass.Pane;
        if (p.EndsWith("_trapdoor")) return ShapeClass.Trapdoor;
        if (p.EndsWith("_door")) return ShapeClass.Door;
        if (p.EndsWith("_carpet")) return ShapeClass.Carpet;
        if (p.EndsWith("_pressure_plate")) return ShapeClass.PressurePlate;
        if (p.EndsWith("_button")) return ShapeClass.Button;
        if (p.EndsWith("_bed")) return ShapeClass.Bed;
        if (p.EndsWith("_coral") || p.EndsWith("_coral_fan") || p.EndsWith("_coral_wall_fan")) return ShapeClass.Coral;
        if (p.Contains("leaves")) return ShapeClass.Leaves;
        if (p.Contains("glass") || p == "ice" || p == "frosted_ice") return ShapeClass.Transparent;
        if (IsPlant(p)) return ShapeClass.Plant;
        if (IsNonCube(p)) return ShapeClass.Other;
        return ShapeClass.FullBlock;
    }

    private static bool IsPlant(string p) =>
        p.EndsWith("_sapling") || p.EndsWith("_tulip") || p.EndsWith("_mushroom") || p.EndsWith("_flower") ||
        p.EndsWith("_roots") || p.EndsWith("_fungus") || p.EndsWith("_coral") || p.EndsWith("_coral_fan") ||
        p.EndsWith("_coral_wall_fan") || p.StartsWith("potted_") || p.EndsWith("_petals") || p.EndsWith("_bush") ||
        p is "short_grass" or "tall_grass" or "fern" or "large_fern" or "dead_bush" or "bush" or "poppy" or "dandelion" or "allium"
            or "azure_bluet" or "blue_orchid" or "oxeye_daisy" or "cornflower" or "lily_of_the_valley" or "wither_rose"
            or "sunflower" or "lilac" or "rose_bush" or "peony" or "sugar_cane" or "vine" or "lily_pad" or "wheat"
            or "carrots" or "potatoes" or "beetroots" or "nether_wart" or "cocoa" or "seagrass" or "tall_seagrass" or "kelp"
            or "kelp_plant" or "bamboo" or "torchflower" or "pitcher_plant" or "pink_petals" or "spore_blossom" or "hanging_roots"
            or "glow_lichen" or "moss_carpet" or "cactus_flower" or "short_dry_grass" or "tall_dry_grass" or "firefly_bush" or "leaf_litter";

    private static bool IsNonCube(string p) =>
        p.EndsWith("_head") || p.EndsWith("_skull") || p.Contains("candle") || p.EndsWith("lantern") && !p.Equals("sea_lantern") ||
        p.EndsWith("chain") || p is "ladder" or "end_rod" or "lightning_rod" or "flower_pot" or "cake" or "cobweb" or "snow"
            or "cactus" or "chorus_plant" or "chorus_flower" or "dirt_path" or "farmland" or "turtle_egg" or "sniffer_egg"
            or "sea_pickle" or "amethyst_cluster" or "large_amethyst_bud" or "medium_amethyst_bud" or "small_amethyst_bud"
            or "big_dripleaf" or "big_dripleaf_stem" or "small_dripleaf" or "frogspawn" or "heavy_core" or "dried_ghast"
            or "creaking_heart" or "resin_clump" or "copper_golem_statue" or "shelf" || p.EndsWith("_shelf");

    /// <summary>Clases de reserva cuando no hay ningún candidato de la misma familia en la versión de destino.</summary>
    public static IEnumerable<ShapeClass> Fallbacks(ShapeClass c) => c switch
    {
        ShapeClass.HangingSign => [ShapeClass.Sign, ShapeClass.WallSign],
        ShapeClass.Wall => [ShapeClass.Fence],
        // Para el resto no hay reserva: es mejor avisar que proponer una forma engañosa.
        _ => [],
    };
}
