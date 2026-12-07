using System.Globalization;
using SchematicStudio.Core.Model;

namespace SchematicStudio.Core.Legacy;

/// <summary>
/// Traducción inversa: estado de bloque moderno → id:data de Minecraft ≤ 1.12.2.
/// Se construye invirtiendo <see cref="LegacyBlockMapping"/>, de modo que leer y volver a escribir
/// un .schematic conserva exactamente los mismos bloques. Para estados modernos con propiedades
/// que 1.12 no tenía (waterlogged, shape...), se elige la variante legacy cuyas propiedades
/// coinciden en mayor número.
/// </summary>
public static class LegacyBlockReverseMapping
{
    public readonly record struct LegacyId(int Id, int Data);

    private sealed record Candidate(BlockState State, LegacyId Legacy);

    private static readonly Lazy<(Dictionary<string, LegacyId> exact, Dictionary<string, List<Candidate>> byName)> Tables = new(Build);

    private static readonly HashSet<string> DoublePlants = ["sunflower", "lilac", "tall_grass", "large_fern", "rose_bush", "peony"];

    private static (Dictionary<string, LegacyId>, Dictionary<string, List<Candidate>>) Build()
    {
        var exact = new Dictionary<string, LegacyId>(StringComparer.Ordinal);
        var byName = new Dictionary<string, List<Candidate>>(StringComparer.Ordinal);
        for (int id = 0; id < 256; id++)
        for (int data = 0; data < 16; data++)
        {
            var state = LegacyBlockMapping.Map(id, data);
            if (state.Namespace != "minecraft") continue;
            var key = state.ToString();
            exact.TryAdd(key, new LegacyId(id, data));
            if (!byName.TryGetValue(state.Name, out var list)) byName[state.Name] = list = new List<Candidate>();
            if (!list.Any(c => c.State == state)) list.Add(new Candidate(state, new LegacyId(id, data)));
        }

        // En 1.12 varios data pueden describir el mismo estado (p. ej. cofre 0, 1 y 2 = norte), pero solo uno es válido:
        // el juego cambia 0/1 por 2 al guardar. Si un estado sale de 0 o 1 y también de un valor entre 2 y 5, se usa este.
        // (Detectado colocando .schematic exportados en un servidor 1.12.2: cofres, hornos, escaleras de mano,
        // carteles y estandartes de pared mirando al norte quedaban con data 0.)
        // Solo en los bloques que guardan su orientación horizontal como 2–5 (cofres, hornos, escaleras de mano,
        // carteles y estandartes de pared, tolvas); en otros (camas, calabazas, vallas…) 0 y 1 son valores válidos.
        int[] facing2to5 = [54, 61, 62, 65, 68, 130, 146, 154, 177];
        foreach (int id in facing2to5)
        {
            var byState = Enumerable.Range(0, 16).GroupBy(d => LegacyBlockMapping.Map(id, d).ToString());
            foreach (var g in byState)
            {
                var datas = g.ToList();
                if (exact.TryGetValue(g.Key, out var current) && current.Id == id && current.Data <= 1 &&
                    datas.Any(d => d <= 1) && datas.FirstOrDefault(d => d is >= 2 and <= 5) is int valid and > 0)
                    exact[g.Key] = new LegacyId(id, valid);
            }
        }

        // Preferencias: bloques fuente (no fluyentes), hojas que no se descomponen y antorchas de suelo «estándar».
        exact["minecraft:water"] = new LegacyId(9, 0);
        exact["minecraft:lava"] = new LegacyId(11, 0);
        exact["minecraft:torch"] = new LegacyId(50, 5);
        exact["minecraft:redstone_torch[lit=true]"] = new LegacyId(76, 5);
        exact["minecraft:redstone_torch[lit=false]"] = new LegacyId(75, 5);
        string[] leaves = ["oak", "spruce", "birch", "jungle"];
        for (int i = 0; i < 4; i++) exact[$"minecraft:{leaves[i]}_leaves[persistent=true]"] = new LegacyId(18, i | 4);
        exact["minecraft:acacia_leaves[persistent=true]"] = new LegacyId(161, 4);
        exact["minecraft:dark_oak_leaves[persistent=true]"] = new LegacyId(161, 5);
        return (exact, byName);
    }

    /// <summary>Intenta traducir el estado. <paramref name="exact"/> indica si se han conservado todas las propiedades relevantes.</summary>
    public static bool TryMap(BlockState state, out LegacyId legacy, out bool exact)
    {
        exact = true;
        // IDs desconocidos que se conservaron al importar: se devuelven tal cual.
        if (state.Name.StartsWith("schematicstudio:legacy_", StringComparison.Ordinal))
        {
            var parts = state.Name["schematicstudio:legacy_".Length..].Split('_');
            if (parts.Length == 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var i) &&
                int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var d))
            {
                legacy = new LegacyId(i, d);
                return true;
            }
        }

        var (exactTable, byName) = Tables.Value;
        if (exactTable.TryGetValue(state.ToString(), out legacy)) return true;

        // En 1.12 los botones de suelo/techo no tenían dirección y las palancas solo dos ejes: se normaliza.
        if ((state.Path.EndsWith("_button", StringComparison.Ordinal) || state.Path == "lever") &&
            state.Properties.GetValueOrDefault("face") is "floor" or "ceiling")
        {
            var f = state.Properties.GetValueOrDefault("facing");
            var normalized = state.Path == "lever" ? (f is "east" or "west" ? "west" : "north") : "north";
            if (f != normalized)
                return TryMap(state.With("facing", normalized), out legacy, out exact);
        }

        var path = state.Path;
        // Plantas dobles: la mitad superior no guarda la especie en 1.12 (data 8).
        if (DoublePlants.Contains(path) && state.Properties.GetValueOrDefault("half") == "upper")
        {
            legacy = new LegacyId(175, 8);
            return true;
        }
        if (path.EndsWith("_leaves") && exactTable.TryGetValue($"{state.Name}[persistent=true]", out legacy))
        {
            exact = state.Properties.GetValueOrDefault("persistent", "true") == "true";
            return true;
        }
        // Agua y lava: level=0 es la fuente, que en 1.12 es el bloque quieto (9/11) sin pérdida. Los demás niveles
        // (agua que corre) no se conservan: se aproximan a la fuente.
        if (path is "water" or "lava" && exactTable.TryGetValue(state.Name, out legacy))
        {
            exact = state.Properties.GetValueOrDefault("level", "0") == "0";
            return true;
        }
        if (state.Name == "minecraft:redstone_torch")
        {
            legacy = state.Properties.GetValueOrDefault("lit") == "false" ? new LegacyId(75, 5) : new LegacyId(76, 5);
            return true;
        }

        if (!byName.TryGetValue(state.Name, out var candidates))
        {
            legacy = default;
            exact = false;
            return false;
        }

        // Mejor candidato: todas sus propiedades están en el estado moderno y coinciden el mayor número.
        Candidate? best = null;
        int bestScore = -1;
        foreach (var c in candidates)
        {
            if (!c.State.Properties.All(p => state.Properties.TryGetValue(p.Key, out var v) && v == p.Value)) continue;
            int score = c.State.Properties.Count;
            if (score > bestScore) { best = c; bestScore = score; }
        }
        if (best is null)
        {
            best = candidates[0];
            exact = false;
        }
        else
        {
            // Propiedades modernas sin equivalente legacy (waterlogged, shape...) no cuentan como pérdida relevante.
            // En las puertas, cada mitad guarda parte del estado (abajo: facing y open; arriba: hinge y powered) y el
            // juego lo reconstruye con las dos: lo que guarda la otra mitad tampoco se pierde.
            bool door = LegacyBlockMapping.Doors.ContainsValue(path);
            exact = state.Properties.Keys.All(k => best.State.Properties.ContainsKey(k) || IgnorableProperty(k) ||
                                                   door && k is "facing" or "open" or "hinge" or "powered");
        }
        // Se respetan las preferencias de la tabla exacta (agua/lava quietas, hojas persistentes, antorcha estándar...).
        legacy = exactTable.TryGetValue(best.State.ToString(), out var preferred) ? preferred : best.Legacy;
        return true;
    }

    /// <summary>Propiedades que en 1.12 se calculaban solas en el juego o no existían.</summary>
    public static bool IgnorableProperty(string key) => key is "waterlogged" or "shape" or "north" or "south" or "east" or "west"
        or "up" or "down" or "distance" or "snowy" or "powered" or "occupied" or "triggered" or "power" or "in_wall"
        or "attached" or "disarmed" or "conditional" or "locked" or "type" or "short" or "enabled" or "has_book" or "lit";
}
