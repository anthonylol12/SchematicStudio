using SchematicStudio.VersionDatabase;

namespace SchematicStudio.BlockMatcher;

/// <summary>Candidato de sustitución con su puntuación (0–1) y el desglose.</summary>
public sealed record MatchCandidate(string Name, double Score, double ColorScore, double TextureScore, double NameScore, double DeltaE, ShapeClass Shape)
{
    public int Percent => (int)Math.Round(Score * 100);
}

/// <summary>
/// Busca, entre los bloques disponibles en la versión de destino, los más parecidos a uno dado.
/// Prioridades (según el diseño de Schematic Studio):
/// 1) compatibilidad con la versión de destino, 2) similitud visual (color CIEDE2000 + contraste de textura),
/// 3) conservación de la forma (misma familia), 4) material/nombre parecido.
/// </summary>
public sealed class BlockSimilarity(BlockDatabase database)
{
    /// <summary>Pesos de la puntuación final.</summary>
    public const double ColorWeight = 0.60, TextureWeight = 0.13, MaterialWeight = 0.15, NameWeight = 0.12;

    /// <summary>Familias de material: a igualdad de color se prefiere madera por madera, piedra por piedra...</summary>
    public enum Material { Unknown, Wood, Stone, Wool, Concrete, Terracotta, Glass, Metal, Soil, Organic, Ore, Nether, End }

    public static Material MaterialOf(string name)
    {
        var p = name.Contains(':') ? name[(name.IndexOf(':') + 1)..] : name;
        if (p.Contains("_ore")) return Material.Ore;
        if (p.Contains("planks") || p.EndsWith("_log") || p.EndsWith("_wood") || p.EndsWith("_stem") || p.EndsWith("_hyphae") ||
            p.Contains("bamboo") || p.StartsWith("stripped_") || p is "bookshelf" or "barrel" or "crafting_table" ||
            WoodPrefixes.Any(w => p.StartsWith(w + "_") && (p.EndsWith("_stairs") || p.EndsWith("_slab") || p.EndsWith("_fence") ||
                p.EndsWith("_fence_gate") || p.EndsWith("_door") || p.EndsWith("_trapdoor") || p.EndsWith("_button") ||
                p.EndsWith("_pressure_plate") || p.EndsWith("_sign") || p.EndsWith("_shelf"))))
            return Material.Wood;
        if (p.Contains("wool") || p.EndsWith("_carpet")) return Material.Wool;
        if (p.Contains("concrete")) return Material.Concrete;
        if (p.Contains("terracotta")) return Material.Terracotta;
        if (p.Contains("glass")) return Material.Glass;
        if (p.Contains("nether") || p.Contains("crimson") || p.Contains("warped") || p.Contains("blackstone") || p.Contains("basalt") || p == "netherrack" || p.Contains("soul")) return Material.Nether;
        if (p.Contains("end_stone") || p.Contains("purpur") || p.Contains("chorus")) return Material.End;
        if (p.Contains("copper") || p.StartsWith("iron_") || p.StartsWith("gold_") || p.Contains("netherite") || p is "iron_bars" or "chain" or "iron_chain") return Material.Metal;
        if (p.Contains("dirt") || p.Contains("grass_block") || p.Contains("mud") && !p.Contains("brick") || p.Contains("moss") || p is "podzol" or "mycelium" or "clay" or "sand" or "red_sand" or "gravel" or "farmland" or "snow_block" or "snow")
            return Material.Soil;
        if (p.Contains("leaves") || p.Contains("mushroom") || p.Contains("wart_block") || p is "hay_block" or "melon" or "pumpkin" or "sponge" or "wet_sponge" or "dried_kelp_block")
            return Material.Organic;
        if (p.Contains("stone") || p.Contains("brick") || p.Contains("quartz") || p.Contains("prismarine") || p.Contains("deepslate") ||
            p.Contains("tuff") || p.Contains("granite") || p.Contains("diorite") || p.Contains("andesite") || p.Contains("calcite") ||
            p.Contains("dripstone") || p.Contains("obsidian") || p.Contains("tile"))
            return Material.Stone;
        return Material.Unknown;
    }

    private static readonly string[] WoodPrefixes =
        ["oak", "spruce", "birch", "jungle", "acacia", "dark_oak", "mangrove", "cherry", "bamboo", "crimson", "warped", "pale_oak"];

    /// <summary>Familias de forma en las que solo se acepta un sustituto con nombre/función relacionada.</summary>
    private static bool RequiresRelatedName(ShapeClass c) => c is ShapeClass.Functional or ShapeClass.Other or ShapeClass.Technical;

    /// <summary>ΔE2000 a partir del cual la similitud de color se considera nula.</summary>
    public const double MaxDeltaE = 40;

    private static readonly string[] MaterialTokens =
    [
        "white", "orange", "magenta", "light_blue", "yellow", "lime", "pink", "gray", "light_gray", "cyan", "purple", "blue",
        "brown", "green", "red", "black", "wool", "concrete", "terracotta", "glazed", "planks", "log", "wood", "stem", "hyphae",
        "stone", "cobblestone", "brick", "bricks", "sandstone", "quartz", "prismarine", "purpur", "nether", "end", "copper",
        "deepslate", "tuff", "granite", "diorite", "andesite", "mud", "glass", "leaves", "ice", "snow", "polished", "smooth",
        "mossy", "cracked", "chiseled", "cut", "stripped", "oak", "spruce", "birch", "jungle", "acacia", "dark_oak", "mangrove",
        "cherry", "bamboo", "crimson", "warped", "pale_oak", "iron", "gold", "diamond", "emerald", "lapis", "coal", "ore",
    ];

    public BlockDatabase Database { get; } = database;

    /// <summary>Candidatos ordenados por puntuación descendente.</summary>
    public IReadOnlyList<MatchCandidate> FindCandidates(string sourceName, GameVersion target, int max = 25)
    {
        var shape = BlockShape.Classify(sourceName);
        var pool = target.Blocks.Where(n => BlockShape.Classify(n) == shape).ToList();
        if (pool.Count == 0)
        {
            foreach (var fallback in BlockShape.Fallbacks(shape))
            {
                pool = target.Blocks.Where(n => BlockShape.Classify(n) == fallback).ToList();
                if (pool.Count > 0) break;
            }
        }
        bool strict = RequiresRelatedName(shape);
        return pool
            .Where(n => n != sourceName)
            .Select(n => Score(sourceName, n))
            .Where(c => c is not null && (!strict || c.NameScore > 0))
            .Select(c => c!)
            .OrderByDescending(c => c.Score)
            .ThenBy(c => c.Name, StringComparer.Ordinal)
            .Take(max)
            .ToList();
    }

    /// <summary>Puntuación entre dos bloques; null si falta la información visual de alguno.</summary>
    public MatchCandidate? Score(string sourceName, string candidateName)
    {
        var a = Database.Visual(sourceName);
        var b = Database.Visual(candidateName);
        if (a is null || b is null) return null;

        double dE = ColorLab.DeltaE2000(ColorLab.FromRgb(a.R, a.G, a.B), ColorLab.FromRgb(b.R, b.G, b.B));
        double color = Math.Max(0, 1 - dE / MaxDeltaE);
        double texture = 1 - Math.Min(1, Math.Abs(a.Contrast - b.Contrast) / 40.0);
        // La transparencia (cristal, hojas) también es parte de la apariencia.
        texture *= 1 - Math.Min(1, Math.Abs(a.Coverage - b.Coverage));
        double name = NameSimilarity(sourceName, candidateName);
        var ma = MaterialOf(sourceName);
        double material = ma != Material.Unknown && ma == MaterialOf(candidateName) ? 1 : 0;
        double score = ColorWeight * color + TextureWeight * texture + MaterialWeight * material + NameWeight * name;
        return new MatchCandidate(candidateName, score, color, texture, name, dE, BlockShape.Classify(candidateName));
    }

    private static double NameSimilarity(string a, string b)
    {
        var ta = Tokens(a);
        var tb = Tokens(b);
        if (ta.Count == 0 || tb.Count == 0) return 0;
        int shared = ta.Intersect(tb).Count();
        return (double)shared / Math.Max(ta.Count, tb.Count);
    }

    private static HashSet<string> Tokens(string name)
    {
        var p = name.Contains(':') ? name[(name.IndexOf(':') + 1)..] : name;
        var set = new HashSet<string>(StringComparer.Ordinal);
        // Tokens compuestos primero ("light_blue", "dark_oak"...).
        foreach (var t in MaterialTokens.Where(t => t.Contains('_')))
            if (p.Contains(t)) { set.Add(t); p = p.Replace(t, " "); }
        foreach (var part in p.Split('_', ' ', StringSplitOptions.RemoveEmptyEntries))
            if (MaterialTokens.Contains(part)) set.Add(part);
        return set;
    }
}
