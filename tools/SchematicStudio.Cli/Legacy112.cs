using SchematicStudio.Core.Nbt;

/// <summary>
/// Utilidades para probar .schematic en un servidor 1.12.2 real: nombres de bloque de 1.12 por ID numérico (los
/// comandos de 1.12 ya no aceptan números) y lectura directa de Blocks/Data/AddBlocks del archivo.
/// </summary>
internal static class Legacy112
{
    public static readonly string?[] Names = BuildNames();

    private static string?[] BuildNames()
    {
        var n = new string?[256];
        string[] list =
        [
            "air", "stone", "grass", "dirt", "cobblestone", "planks", "sapling", "bedrock", "flowing_water", "water",
            "flowing_lava", "lava", "sand", "gravel", "gold_ore", "iron_ore", "coal_ore", "log", "leaves", "sponge",
            "glass", "lapis_ore", "lapis_block", "dispenser", "sandstone", "noteblock", "bed", "golden_rail", "detector_rail", "sticky_piston",
            "web", "tallgrass", "deadbush", "piston", "piston_head", "wool", "piston_extension", "yellow_flower", "red_flower", "brown_mushroom",
            "red_mushroom", "gold_block", "iron_block", "double_stone_slab", "stone_slab", "brick_block", "tnt", "bookshelf", "mossy_cobblestone", "obsidian",
            "torch", "fire", "mob_spawner", "oak_stairs", "chest", "redstone_wire", "diamond_ore", "diamond_block", "crafting_table", "wheat",
            "farmland", "furnace", "lit_furnace", "standing_sign", "wooden_door", "ladder", "rail", "stone_stairs", "wall_sign", "lever",
            "stone_pressure_plate", "iron_door", "wooden_pressure_plate", "redstone_ore", "lit_redstone_ore", "unlit_redstone_torch", "redstone_torch", "stone_button", "snow_layer", "ice",
            "snow", "cactus", "clay", "reeds", "jukebox", "fence", "pumpkin", "netherrack", "soul_sand", "glowstone",
            "portal", "lit_pumpkin", "cake", "unpowered_repeater", "powered_repeater", "stained_glass", "trapdoor", "monster_egg", "stonebrick", "brown_mushroom_block",
            "red_mushroom_block", "iron_bars", "glass_pane", "melon_block", "pumpkin_stem", "melon_stem", "vine", "fence_gate", "brick_stairs", "stone_brick_stairs",
            "mycelium", "waterlily", "nether_brick", "nether_brick_fence", "nether_brick_stairs", "nether_wart", "enchanting_table", "brewing_stand", "cauldron", "end_portal",
            "end_portal_frame", "end_stone", "dragon_egg", "redstone_lamp", "lit_redstone_lamp", "double_wooden_slab", "wooden_slab", "cocoa", "sandstone_stairs", "emerald_ore",
            "ender_chest", "tripwire_hook", "tripwire", "emerald_block", "spruce_stairs", "birch_stairs", "jungle_stairs", "command_block", "beacon", "cobblestone_wall",
            "flower_pot", "carrots", "potatoes", "wooden_button", "skull", "anvil", "trapped_chest", "light_weighted_pressure_plate", "heavy_weighted_pressure_plate", "unpowered_comparator",
            "powered_comparator", "daylight_detector", "redstone_block", "quartz_ore", "hopper", "quartz_block", "quartz_stairs", "activator_rail", "dropper", "stained_hardened_clay",
            "stained_glass_pane", "leaves2", "log2", "acacia_stairs", "dark_oak_stairs", "slime", "barrier", "iron_trapdoor", "prismarine", "sea_lantern",
            "hay_block", "carpet", "hardened_clay", "coal_block", "packed_ice", "double_plant", "standing_banner", "wall_banner", "daylight_detector_inverted", "red_sandstone",
            "red_sandstone_stairs", "double_stone_slab2", "stone_slab2", "spruce_fence_gate", "birch_fence_gate", "jungle_fence_gate", "dark_oak_fence_gate", "acacia_fence_gate", "spruce_fence", "birch_fence",
            "jungle_fence", "dark_oak_fence", "acacia_fence", "spruce_door", "birch_door", "jungle_door", "acacia_door", "dark_oak_door", "end_rod", "chorus_plant",
            "chorus_flower", "purpur_block", "purpur_pillar", "purpur_stairs", "purpur_double_slab", "purpur_slab", "end_bricks", "beetroots", "grass_path", "end_gateway",
            "repeating_command_block", "chain_command_block", "frosted_ice", "magma", "nether_wart_block", "red_nether_brick", "bone_block", "structure_void", "observer",
        ];
        for (int i = 0; i < list.Length; i++) n[i] = list[i];
        string[] colors = ["white", "orange", "magenta", "light_blue", "yellow", "lime", "pink", "gray", "silver", "cyan", "purple", "blue", "brown", "green", "red", "black"];
        for (int i = 0; i < 16; i++) { n[219 + i] = colors[i] + "_shulker_box"; n[235 + i] = colors[i] + "_glazed_terracotta"; }
        n[251] = "concrete"; n[252] = "concrete_powder"; n[255] = "structure_block";
        return n;
    }

    /// <summary>Bloques de un .schematic tal como están en el archivo (id, data) por posición (x, y, z).</summary>
    public static (int W, int H, int L, Func<int, int, int, (int Id, int Data)> Get) Read(string path)
    {
        var root = NbtSerializer.ReadFile(path).Root;
        int w = root.Get<NbtShort>("Width").Value, h = root.Get<NbtShort>("Height").Value, l = root.Get<NbtShort>("Length").Value;
        var blocks = root.Get<NbtByteArray>("Blocks").Value;
        var data = root.Get<NbtByteArray>("Data").Value;
        byte[]? add = root.TryGet<NbtByteArray>("AddBlocks", out var a) ? a.Value : null;
        return (w, h, l, (x, y, z) =>
        {
            int i = (y * l + z) * w + x;
            int id = blocks[i] & 0xFF;
            if (add is not null) id |= ((i & 1) == 0 ? add[i >> 1] & 0x0F : (add[i >> 1] >> 4) & 0x0F) << 8;
            return (id, data[i] & 0x0F);
        });
    }

    /// <summary>Órdenes /setblock de 1.12 para colocar el .schematic, de abajo arriba (los bloques apoyados van después de su soporte).</summary>
    public static int Place(string path, int ox, int oy, int oz, string output)
    {
        var (w, h, l, get) = Read(path);
        var lines = new List<string>();
        int skipped = 0;
        // Primero los bloques normales y después los que van sujetos a otro (antorchas, palancas, botones, escaleras de
        // mano, carteles y estandartes de pared, enredaderas, trampillas, cacao, ganchos): si no, se caen al colocarlos.
        int[] attached = [50, 65, 68, 69, 75, 76, 77, 96, 106, 127, 131, 143, 167, 177];
        foreach (bool second in new[] { false, true })
        for (int y = 0; y < h; y++)
        for (int z = 0; z < l; z++)
        for (int x = 0; x < w; x++)
        {
            var (id, data) = get(x, y, z);
            if (id == 0 || attached.Contains(id) != second) continue;
            if (id > 255 || Names[id] is null) { if (!second) skipped++; continue; }
            lines.Add($"setblock {ox + x} {oy + y} {oz + z} minecraft:{Names[id]} {data} replace");
        }
        File.WriteAllLines(output, lines);
        Console.WriteLine($"{lines.Count:N0} órdenes ({w}×{h}×{l}){(skipped > 0 ? $", {skipped} bloques sin nombre de 1.12" : "")}");
        return 0;
    }

    /// <summary>Compara el id:data que guardó el juego 1.12 en su mundo con el del archivo.</summary>
    public static int Verify(string worldDir, string path, int ox, int oy, int oz)
    {
        var world = new AnvilWorld(Path.Combine(worldDir, "region"));
        var (w, h, l, get) = Read(path);
        long total = 0, same = 0, sameId = 0;
        var diffs = new Dictionary<string, long>();
        string Name(int id) => id < 256 && Names[id] is { } s ? s : id.ToString();
        for (int y = 0; y < h; y++)
        for (int z = 0; z < l; z++)
        for (int x = 0; x < w; x++)
        {
            var expected = get(x, y, z);
            if (expected.Id == 0) continue;
            var actual = world.GetLegacy(ox + x, oy + y, oz + z);
            if (actual is null) continue;
            total++;
            if (actual.Value == expected) { same++; sameId++; continue; }
            if (actual.Value.Id == expected.Id) sameId++;
            var k = $"{Name(expected.Id)}:{expected.Data} → {Name(actual.Value.Id)}:{actual.Value.Data}";
            if (actual.Value.Id == 0 && y > 0) k += $"   (debajo en el archivo: {Name(get(x, y - 1, z).Id)}:{get(x, y - 1, z).Data})";
            diffs[k] = diffs.GetValueOrDefault(k) + 1;
        }
        Console.WriteLine($"{Path.GetFileName(path)}: {total:N0} bloques · mismo bloque {sameId:N0} ({100.0 * sameId / Math.Max(1, total):0.00} %) · mismo id:data {same:N0} ({100.0 * same / Math.Max(1, total):0.00} %)");
        foreach (var (k, v) in diffs.OrderByDescending(kv => kv.Value).Take(25)) Console.WriteLine($"  {v,7:N0}  {k}");
        return 0;
    }
}
