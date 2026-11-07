using SchematicStudio.Core.Model;

namespace SchematicStudio.TransformEngine;

/// <summary>Eje del espejo: X invierte este↔oeste; Z invierte norte↔sur.</summary>
public enum MirrorAxis { X, Z }

/// <summary>
/// Rotación y reflejo de estados de bloque: orientación («facing»), eje, rotación de 16 pasos (carteles,
/// estandartes, cabezas), conexiones (vallas, paneles, muros, redstone, enredaderas...), raíles, orientación
/// de bloques de puzle, y lateralidad (escaleras, bisagras de puertas, cofres dobles) al reflejar.
/// Convención: una rotación en sentido horario vista desde arriba lleva norte→este→sur→oeste.
/// </summary>
public static class BlockStateTransform
{
    private static readonly string[] Horizontal = ["north", "east", "south", "west"];

    private static string RotateDir(string d, int turns)
    {
        int i = Array.IndexOf(Horizontal, d);
        return i < 0 ? d : Horizontal[((i + turns) % 4 + 4) % 4];
    }

    private static string MirrorDir(string d, MirrorAxis axis) => (axis, d) switch
    {
        (MirrorAxis.X, "east") => "west",
        (MirrorAxis.X, "west") => "east",
        (MirrorAxis.Z, "north") => "south",
        (MirrorAxis.Z, "south") => "north",
        _ => d,
    };

    /// <summary>Gira el estado <paramref name="quarterTurnsCw"/> cuartos de vuelta en sentido horario.</summary>
    public static BlockState Rotate(BlockState state, int quarterTurnsCw)
    {
        int turns = ((quarterTurnsCw % 4) + 4) % 4;
        if (turns == 0 || state.Properties.Count == 0) return state;
        return Transform(state, d => RotateDir(d, turns), mirrorChirality: false,
            rotation16: r => (r + 4 * turns) % 16, swapAxisXZ: turns % 2 == 1);
    }

    /// <summary>
    /// Bloques que Minecraft no refleja (su modelo es simétrico): el yunque mirando al norte y al sur es idéntico.
    /// Comprobado colocando estructuras con «/place template … left_right/front_back» en 26.3.
    /// </summary>
    private static readonly HashSet<string> NotMirrored = ["minecraft:anvil", "minecraft:chipped_anvil", "minecraft:damaged_anvil"];

    public static BlockState Mirror(BlockState state, MirrorAxis axis)
    {
        if (state.Properties.Count == 0 || NotMirrored.Contains(state.Name)) return state;
        return Transform(state, d => MirrorDir(d, axis), mirrorChirality: true,
            rotation16: r => axis == MirrorAxis.X ? (16 - r) % 16 : ((8 - r) % 16 + 16) % 16, swapAxisXZ: false);
    }

    private static BlockState Transform(BlockState state, Func<string, string> dir, bool mirrorChirality, Func<int, int> rotation16, bool swapAxisXZ)
    {
        var props = new Dictionary<string, string>(StringComparer.Ordinal);
        // Conexiones por dirección (north/east/south/west): el valor se mueve a la dirección transformada.
        foreach (var (k, v) in state.Properties)
        {
            if (Horizontal.Contains(k)) props[dir(k)] = v;
        }
        foreach (var (k, v) in state.Properties)
        {
            if (Horizontal.Contains(k)) continue;
            props[k] = k switch
            {
                "facing" or "horizontal_facing" => dir(v),
                "axis" when swapAxisXZ => v switch { "x" => "z", "z" => "x", _ => v },
                "rotation" when int.TryParse(v, out var r) => rotation16(r).ToString(),
                "shape" when IsRailShape(v) => RailShape(v, dir),
                "shape" when mirrorChirality => SwapLeftRight(v),
                "hinge" or "type" when mirrorChirality => v switch { "left" => "right", "right" => "left", _ => v },
                "orientation" => string.Join('_', v.Split('_').Select(dir)),
                _ => v,
            };
        }
        return new BlockState(state.Name, props);
    }

    private static string SwapLeftRight(string v) =>
        v.Contains("left") ? v.Replace("left", "right") : v.Contains("right") ? v.Replace("right", "left") : v;

    private static bool IsRailShape(string v) =>
        v is "north_south" or "east_west" or "north_east" or "north_west" or "south_east" or "south_west" || v.StartsWith("ascending_");

    /// <summary>Gira o refleja la forma de un raíl manteniendo los nombres válidos del juego.</summary>
    private static string RailShape(string shape, Func<string, string> dir)
    {
        if (shape.StartsWith("ascending_")) return "ascending_" + dir(shape["ascending_".Length..]);
        var parts = shape.Split('_').Select(dir).ToArray();
        bool hasNs = parts.Any(p => p is "north" or "south"), hasEw = parts.Any(p => p is "east" or "west");
        if (hasNs && !hasEw) return "north_south";
        if (hasEw && !hasNs) return "east_west";
        var ns = parts.First(p => p is "north" or "south");
        var ew = parts.First(p => p is "east" or "west");
        return $"{ns}_{ew}";
    }
}
