using SchematicStudio.BlockMatcher;
using SchematicStudio.VersionDatabase;

namespace SchematicStudio.MaterialLibrary;

/// <summary>Categorías de la biblioteca de bloques.</summary>
public enum BlockCategory
{
    Construccion,
    Decoracion,
    Naturaleza,
    Madera,
    Piedra,
    Minerales,
    Cristales,
    Iluminacion,
    Redstone,
    Transporte,
    Utilidad,
    Otros,
}

/// <summary>Entrada de la biblioteca: un bloque disponible en una versión.</summary>
public sealed record LibraryBlock(
    string Id,
    string DisplayName,
    BlockCategory Category,
    ShapeClass Shape,
    BlockVisual? Visual,
    string Availability);

/// <summary>Biblioteca de bloques de una versión, con categoría, color medido y versión de introducción.</summary>
public static class BlockLibrary
{
    public static string CategoryName(BlockCategory c) => c switch
    {
        BlockCategory.Construccion => "Construcción",
        BlockCategory.Decoracion => "Decoración",
        BlockCategory.Naturaleza => "Naturaleza",
        BlockCategory.Madera => "Madera",
        BlockCategory.Piedra => "Piedra",
        BlockCategory.Minerales => "Minerales",
        BlockCategory.Cristales => "Cristales",
        BlockCategory.Iluminacion => "Iluminación",
        BlockCategory.Redstone => "Redstone",
        BlockCategory.Transporte => "Transporte",
        BlockCategory.Utilidad => "Utilidad",
        _ => "Otros",
    };

    public static IReadOnlyList<LibraryBlock> For(GameVersion version, BlockDatabase db) =>
        version.Blocks
            .Where(b => BlockShape.Classify(b) != ShapeClass.Technical)
            .Select(b => new LibraryBlock(b, Pretty(b), Categorize(b), BlockShape.Classify(b), db.Visual(b), db.DescribeAvailability(b)))
            .OrderBy(b => b.Category).ThenBy(b => b.DisplayName, StringComparer.CurrentCulture)
            .ToList();

    public static BlockCategory Categorize(string id)
    {
        var p = id.Contains(':') ? id[(id.IndexOf(':') + 1)..] : id;
        if (p.EndsWith("rail") || p.Contains("minecart")) return BlockCategory.Transporte;
        if (p.Contains("redstone") || p.Contains("piston") || p.Contains("repeater") || p.Contains("comparator") || p.Contains("observer") ||
            p.Contains("pressure_plate") || p.EndsWith("_button") || p is "lever" or "dispenser" or "dropper" or "hopper" or "target" or
            "daylight_detector" or "tripwire_hook" or "tripwire" or "note_block" or "sculk_sensor" or "calibrated_sculk_sensor" or "crafter" or "tnt"
            || p.EndsWith("copper_bulb"))
            return BlockCategory.Redstone;
        if (p.Contains("torch") || p.Contains("lantern") || p.Contains("lamp") || p.Contains("candle") || p is "glowstone" or "sea_lantern"
            or "shroomlight" or "end_rod" or "froglight" || p.EndsWith("froglight") || p.Contains("campfire"))
            return BlockCategory.Iluminacion;
        if (p.Contains("glass")) return BlockCategory.Cristales;
        if (p.EndsWith("_ore") || p.StartsWith("raw_") || p is "iron_block" or "gold_block" or "diamond_block" or "emerald_block" or "lapis_block"
            or "redstone_block" or "coal_block" or "netherite_block" or "amethyst_block" or "budding_amethyst" or "ancient_debris" || p.Contains("copper"))
            return BlockCategory.Minerales;
        var shape = BlockShape.Classify(id);
        if (shape is ShapeClass.Functional) return BlockCategory.Utilidad;
        if (shape is ShapeClass.Plant or ShapeClass.Leaves or ShapeClass.Coral ||
            p is "grass_block" or "dirt" or "coarse_dirt" or "podzol" or "mycelium" or "sand" or "red_sand" or "gravel" or "clay" or "snow" or "snow_block"
            or "ice" or "packed_ice" or "blue_ice" or "water" or "lava" or "moss_block" or "mud" or "rooted_dirt" or "pumpkin" or "melon" or "cactus"
            or "bee_nest" or "mangrove_roots" or "muddy_mangrove_roots" or "dripstone_block" or "pointed_dripstone" or "sculk" or "pale_moss_block")
            return BlockCategory.Naturaleza;
        if (shape is ShapeClass.Banner or ShapeClass.WallBanner or ShapeClass.Bed or ShapeClass.Carpet or ShapeClass.Sign or ShapeClass.WallSign
            or ShapeClass.HangingSign or ShapeClass.Other || p.Contains("terracotta") || p.Contains("wool") || p.Contains("concrete") || p.EndsWith("_head")
            || p.EndsWith("_skull") || p.StartsWith("potted_") || p == "flower_pot")
            return BlockCategory.Decoracion;
        var material = BlockSimilarity.MaterialOf(id);
        if (material == BlockSimilarity.Material.Wood) return BlockCategory.Madera;
        if (material is BlockSimilarity.Material.Stone or BlockSimilarity.Material.Nether or BlockSimilarity.Material.End) return BlockCategory.Piedra;
        if (shape is ShapeClass.FullBlock or ShapeClass.Stairs or ShapeClass.Slab or ShapeClass.Wall or ShapeClass.Fence or ShapeClass.FenceGate
            or ShapeClass.Door or ShapeClass.Trapdoor or ShapeClass.Pane or ShapeClass.Falling)
            return BlockCategory.Construccion;
        return BlockCategory.Otros;
    }

    public static string Pretty(string id)
    {
        var path = id.Contains(':') ? id[(id.IndexOf(':') + 1)..] : id;
        return string.Join(' ', path.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
    }
}
