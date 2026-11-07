using SchematicStudio.Core.Model;

namespace SchematicStudio.Core.Legacy;

/// <summary>
/// En 1.12 el archivo no guarda las propiedades que dependen de los vecinos (el juego las calcula al dibujar):
/// conexiones de vallas, paneles, barrotes y muros, cables de redstone, forma de las escaleras y cofres dobles.
/// Esta clase las calcula como Minecraft a partir de los bloques de alrededor, para que el visor y las
/// exportaciones a 1.13+ las tengan (WorldEdit y las estructuras pegan los estados tal cual, sin recalcularlos).
/// </summary>
public static class LegacyShapes
{
    private static readonly string[] Dirs = ["north", "east", "south", "west"];
    private static readonly (int X, int Z)[] Offsets = [(0, -1), (1, 0), (0, 1), (-1, 0)];

    private static int Index(string dir) => Array.IndexOf(Dirs, dir);
    private static string Clockwise(string dir) => Dirs[(Index(dir) + 1) % 4];
    private static string CounterClockwise(string dir) => Dirs[(Index(dir) + 3) % 4];
    private static string Opposite(string dir) => Dirs[(Index(dir) + 2) % 4];
    private static bool SameAxis(string a, string b) => (Index(a) & 1) == (Index(b) & 1);

    /// <summary>Calcula las propiedades que dependen de los vecinos. Devuelve cuántos bloques cambian.</summary>
    public static int Apply(Schematic s)
    {
        var targets = Enumerable.Range(0, s.Palette.Count).Where(i => Kind(s.Palette[i]) != ShapeKind.None).ToHashSet();
        if (targets.Count == 0) return 0;
        var positions = s.Blocks.Find(targets.Contains).ToList();
        var updates = new List<(Int3 Pos, BlockState State)>();
        foreach (var p in positions)
        {
            var state = s.GetBlock(p.X, p.Y, p.Z);
            var updated = Kind(state) switch
            {
                ShapeKind.Fence or ShapeKind.Pane or ShapeKind.Wall => Connections(s, p, state),
                ShapeKind.Wire => Wire(s, p, state),
                ShapeKind.Stairs => Stairs(s, p, state),
                ShapeKind.Chest => Chest(s, p, state),
                _ => state,
            };
            if (updated != state) updates.Add((p, updated));
        }
        // Se escriben al final: cada cálculo usa los estados originales de los vecinos (que no dependen de la forma).
        foreach (var (p, st) in updates) s.SetBlock(p.X, p.Y, p.Z, st);
        return updates.Count;
    }

    private enum ShapeKind { None, Fence, Pane, Wall, Wire, Stairs, Chest }

    private static ShapeKind Kind(BlockState b)
    {
        var n = b.Path;
        if (n.EndsWith("_fence", StringComparison.Ordinal)) return ShapeKind.Fence;
        if (n.EndsWith("glass_pane", StringComparison.Ordinal) || n == "iron_bars") return ShapeKind.Pane;
        if (n.EndsWith("_wall", StringComparison.Ordinal) && !n.Contains("sign") && !n.Contains("banner") && !n.Contains("torch")) return ShapeKind.Wall;
        if (n == "redstone_wire") return ShapeKind.Wire;
        if (n.EndsWith("_stairs", StringComparison.Ordinal)) return ShapeKind.Stairs;
        if (n is "chest" or "trapped_chest") return ShapeKind.Chest;
        return ShapeKind.None;
    }

    private static BlockState? At(Schematic s, int x, int y, int z) => s.Contains(x, y, z) ? s.GetBlock(x, y, z) : null;

    private static BlockState With(BlockState b, params (string Key, string Value)[] values)
    {
        var props = new Dictionary<string, string>(b.Properties, StringComparer.Ordinal);
        foreach (var (k, v) in values) props[k] = v;
        return new BlockState(b.Name, props);
    }

    /// <summary>
    /// Bloque con la cara completa y opaca (vallas y paneles se unen a él). Aproximación por nombre: todo lo que no
    /// es aire, líquido, planta, losa, escalera ni un bloque pequeño o transparente.
    /// </summary>
    internal static bool IsSolid(BlockState? b)
    {
        if (b is null || b.IsEmpty) return false;
        var n = b.Path;
        if (n.EndsWith("_slab", StringComparison.Ordinal)) return b.Properties.GetValueOrDefault("type") == "double";
        if (n is "grass_block" or "bedrock" or "redstone_block" or "redstone_ore" or "deepslate_redstone_ore" or "redstone_lamp"
            or "brown_mushroom_block" or "red_mushroom_block" or "mushroom_stem" or "packed_ice" or "blue_ice" or "snow_block"
            || n.EndsWith("coral_block", StringComparison.Ordinal)) return true;
        string[] notSolid =
        [
            "stairs", "fence", "wall", "pane", "bars", "door", "torch", "sign", "banner", "flower", "sapling",
            "grass", "fern", "bush", "rail", "redstone", "repeater", "comparator", "button", "lever", "pressure_plate", "carpet",
            "snow", "ladder", "vine", "cobweb", "water", "lava", "fire", "bed", "chest", "cactus", "cake", "pot", "skull", "head",
            "portal", "sugar_cane", "wheat", "carrots", "potatoes", "beetroots", "stem", "lily", "hopper", "anvil", "brewing",
            "cauldron", "enchanting", "end_rod", "beacon", "piston_head", "dandelion", "poppy", "orchid", "allium", "bluet",
            "tulip", "daisy", "mushroom", "nether_wart", "tripwire", "daylight", "slab", "barrier", "chorus", "cocoa",
            "dragon_egg", "frame", "spawner", "structure_void", "kelp", "seagrass", "coral",
        ];
        return !notSolid.Any(w => n.Contains(w, StringComparison.Ordinal));
    }

    private static bool IsWoodFence(BlockState b) => b.Path.EndsWith("_fence", StringComparison.Ordinal) && b.Path != "nether_brick_fence";

    private static bool Connects(BlockState self, ShapeKind kind, BlockState? n, string dir)
    {
        if (n is null || n.IsEmpty) return false;
        var nk = Kind(n);
        // Puerta de valla: se une si está en la línea (su orientación es perpendicular a la dirección).
        if (n.Path.EndsWith("_fence_gate", StringComparison.Ordinal))
            return kind is ShapeKind.Fence or ShapeKind.Wall && !SameAxis(n.Properties.GetValueOrDefault("facing", "north"), dir);
        return kind switch
        {
            ShapeKind.Fence => nk == ShapeKind.Fence ? IsWoodFence(self) == IsWoodFence(n) : IsSolid(n),
            ShapeKind.Pane => nk is ShapeKind.Pane or ShapeKind.Wall || IsSolid(n),
            ShapeKind.Wall => nk is ShapeKind.Wall or ShapeKind.Pane || IsSolid(n),
            _ => false,
        };
    }

    private static BlockState Connections(Schematic s, Int3 p, BlockState b)
    {
        var kind = Kind(b);
        var values = new List<(string, string)>();
        // Muros (1.16+): un lado es «tall» si encima hay un bloque que lo cubre (bloque completo u otro muro); si no, «low».
        var aboveBlock = At(s, p.X, p.Y + 1, p.Z);
        string wallSide = IsSolid(aboveBlock) || (aboveBlock is not null && Kind(aboveBlock) == ShapeKind.Wall) ? "tall" : "low";
        var connected = new bool[4];
        for (int i = 0; i < 4; i++)
        {
            connected[i] = Connects(b, kind, At(s, p.X + Offsets[i].X, p.Y, p.Z + Offsets[i].Z), Dirs[i]);
            values.Add((Dirs[i], kind == ShapeKind.Wall ? (connected[i] ? wallSide : "none") : connected[i] ? "true" : "false"));
        }
        if (kind == ShapeKind.Wall)
        {
            // El poste central se dibuja salvo en tramos rectos (dos lados opuestos) sin nada encima.
            bool straight = (connected[0] && connected[2] && !connected[1] && !connected[3]) || (connected[1] && connected[3] && !connected[0] && !connected[2]);
            var above = At(s, p.X, p.Y + 1, p.Z);
            values.Add(("up", !straight || (above is not null && !above.IsEmpty) ? "true" : "false"));
        }
        return With(b, values.ToArray());
    }

    // ------------------------------------------------------------------ redstone

    private static bool IsRedstoneComponent(BlockState? n, string dir)
    {
        if (n is null) return false;
        var name = n.Path;
        if (name == "redstone_wire") return true;
        if (name is "repeater") return SameAxis(n.Properties.GetValueOrDefault("facing", "north"), dir);
        if (name is "observer") return n.Properties.GetValueOrDefault("facing") == dir;
        return name is "comparator" or "redstone_torch" or "redstone_wall_torch" or "redstone_block" or "lever" or "daylight_detector"
            or "trapped_chest" or "target" or "detector_rail" or "tripwire_hook" or "lectern" or "sculk_sensor"
            || name.EndsWith("_button", StringComparison.Ordinal) || name.EndsWith("_pressure_plate", StringComparison.Ordinal);
    }

    private static BlockState Wire(Schematic s, Int3 p, BlockState b)
    {
        var above = At(s, p.X, p.Y + 1, p.Z);
        bool coveredAbove = IsSolid(above);
        var sides = new string[4];
        for (int i = 0; i < 4; i++)
        {
            int nx = p.X + Offsets[i].X, nz = p.Z + Offsets[i].Z;
            var n = At(s, nx, p.Y, nz);
            if (IsRedstoneComponent(n, Dirs[i])) sides[i] = "side";
            else if (!coveredAbove && IsSolid(n) && At(s, nx, p.Y + 1, nz)?.Path == "redstone_wire") sides[i] = "up";
            else if (!IsSolid(n) && At(s, nx, p.Y - 1, nz)?.Path == "redstone_wire") sides[i] = "side";
            else sides[i] = "none";
        }
        // Un cable conectado por un solo lado se prolonga en línea recta hacia el contrario (como en el juego).
        int count = sides.Count(x => x != "none");
        if (count == 1)
            for (int i = 0; i < 4; i++)
                if (sides[i] != "none" && sides[(i + 2) % 4] == "none") { sides[(i + 2) % 4] = "side"; break; }
        return With(b, (Dirs[0], sides[0]), (Dirs[1], sides[1]), (Dirs[2], sides[2]), (Dirs[3], sides[3]));
    }

    // ------------------------------------------------------------------ escaleras (algoritmo de StairBlock)

    private static BlockState Stairs(Schematic s, Int3 p, BlockState b)
    {
        var facing = b.Properties.GetValueOrDefault("facing", "north");
        var half = b.Properties.GetValueOrDefault("half", "bottom");
        BlockState? Neighbor(string dir) { int i = Index(dir); return At(s, p.X + Offsets[i].X, p.Y, p.Z + Offsets[i].Z); }
        bool IsStairs(BlockState? n) => n is not null && Kind(n) == ShapeKind.Stairs && n.Properties.GetValueOrDefault("half", "bottom") == half;
        bool CanTakeShape(string dir)
        {
            var n = Neighbor(dir);
            return !IsStairs(n) || n!.Properties.GetValueOrDefault("facing") != facing;
        }

        var shape = "straight";
        var back = Neighbor(facing);
        if (IsStairs(back) && back!.Properties.GetValueOrDefault("facing", "north") is var d1 && !SameAxis(d1, facing) && CanTakeShape(Opposite(d1)))
            shape = d1 == CounterClockwise(facing) ? "outer_left" : "outer_right";
        else
        {
            var front = Neighbor(Opposite(facing));
            if (IsStairs(front) && front!.Properties.GetValueOrDefault("facing", "north") is var d2 && !SameAxis(d2, facing) && CanTakeShape(d2))
                shape = d2 == CounterClockwise(facing) ? "inner_left" : "inner_right";
        }
        return With(b, ("shape", shape));
    }

    // ------------------------------------------------------------------ cofres dobles

    private static BlockState Chest(Schematic s, Int3 p, BlockState b)
    {
        var facing = b.Properties.GetValueOrDefault("facing", "north");
        bool Partner(string dir)
        {
            int i = Index(dir);
            var n = At(s, p.X + Offsets[i].X, p.Y, p.Z + Offsets[i].Z);
            return n is not null && n.Name == b.Name && n.Properties.GetValueOrDefault("facing", "north") == facing;
        }
        // La mitad «left» tiene a su pareja en el sentido horario de su orientación; la «right», en el antihorario.
        var type = Partner(Clockwise(facing)) ? "left" : Partner(CounterClockwise(facing)) ? "right" : "single";
        return With(b, ("type", type));
    }
}
