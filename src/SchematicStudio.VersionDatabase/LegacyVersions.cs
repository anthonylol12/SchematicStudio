using SchematicStudio.Core.Legacy;

namespace SchematicStudio.VersionDatabase;

/// <summary>
/// Versiones con IDs numéricos (1.8–1.12.2). La lista de bloques se deriva de la tabla de
/// traducción legacy según el ID máximo de cada versión:
/// 1.8 → 0–197 · 1.9 → hasta 212 y 255 (bloque de estructuras) · 1.10 → hasta 217 ·
/// 1.11 → hasta 234 (observador, cajas de shulker) · 1.12 → hasta 252 (terracota esmaltada, hormigón).
/// Se añaden las variantes que se guardaban como entidad de bloque (camas de colores en 1.12,
/// estandartes y cabezas).
/// </summary>
public static class LegacyVersions
{
    private static readonly string[] Colors =
        ["white", "orange", "magenta", "light_blue", "yellow", "lime", "pink", "gray", "light_gray", "cyan", "purple", "blue", "brown", "green", "red", "black"];

    public static IReadOnlyList<GameVersion> Create() =>
    [
        Build("1.8.9", 0, maxId: 197, structureBlock: false, coloredBeds: false, dragonHead: false),
        Build("1.9.4", 184, maxId: 212, structureBlock: true, coloredBeds: false, dragonHead: true),
        Build("1.10.2", 512, maxId: 217, structureBlock: true, coloredBeds: false, dragonHead: true),
        Build("1.11.2", 922, maxId: 234, structureBlock: true, coloredBeds: false, dragonHead: true),
        Build("1.12.2", 1343, maxId: 252, structureBlock: true, coloredBeds: true, dragonHead: true),
    ];

    private static GameVersion Build(string id, int dataVersion, int maxId, bool structureBlock, bool coloredBeds, bool dragonHead)
    {
        var blocks = new HashSet<string>(StringComparer.Ordinal);
        void AddId(int blockId)
        {
            for (int meta = 0; meta < 16; meta++)
            {
                var state = LegacyBlockMapping.Map(blockId, meta);
                if (state.Namespace == "minecraft") blocks.Add(state.Name);
            }
        }
        for (int i = 0; i <= maxId; i++) AddId(i);
        if (structureBlock) AddId(255);

        // Variantes guardadas en entidades de bloque.
        foreach (var c in Colors)
        {
            blocks.Add($"minecraft:{c}_banner");
            blocks.Add($"minecraft:{c}_wall_banner");
            if (coloredBeds) blocks.Add($"minecraft:{c}_bed");
        }
        blocks.Add("minecraft:red_bed"); // antes de 1.12 la única cama era la roja
        foreach (var head in new[] { "skeleton_skull", "wither_skeleton_skull", "zombie_head", "player_head", "creeper_head" })
        {
            blocks.Add("minecraft:" + head);
            blocks.Add("minecraft:" + head.Replace("_skull", "_wall_skull").Replace("_head", "_wall_head"));
        }
        if (dragonHead)
        {
            blocks.Add("minecraft:dragon_head");
            blocks.Add("minecraft:dragon_wall_head");
        }

        return new GameVersion { Id = id, DataVersion = dataVersion, IsLegacy = true, Source = "tabla legacy", Blocks = blocks };
    }
}
