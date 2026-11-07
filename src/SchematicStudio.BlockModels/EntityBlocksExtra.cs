using SchematicStudio.Core.Model;

namespace SchematicStudio.BlockModels;

/// <summary>Conducto, estatuas de gólem de cobre y cabeza de dragón (también dibujados como entidad por el juego).</summary>
public sealed partial class BlockModelLibrary
{
    private bool ExtraEntityModel(List<BakedQuad> quads, BlockState state)
    {
        var name = state.Path;
        if (name == "conduit") return Conduit(quads);
        if (name is "dragon_head" or "dragon_wall_head") return DragonHead(quads, state, name == "dragon_wall_head");
        if (name.EndsWith("copper_golem_statue", StringComparison.Ordinal)) return CopperGolemStatue(quads, state, name);
        return false;
    }

    /// <summary>Lados de una caja de modelo de entidad con Y hacia abajo: «-y» arriba; el frente («north») mira al sur del modelo.</summary>
    private static Dictionary<Face, Region> EntityFaces(string texture, Dictionary<string, (int X, int Y, int W, int H)> uv, int refSize) => new()
    {
        [Face.Up] = R(texture, uv["-y"], refSize), [Face.Down] = R(texture, uv["+y"], refSize),
        [Face.South] = R(texture, uv["north"], refSize), [Face.North] = R(texture, uv["south"], refSize),
        [Face.West] = R(texture, uv["west"], refSize), [Face.East] = R(texture, uv["east"], refSize),
    };

    // Conducto inactivo: la carcasa de 6×6×6 en el centro del bloque.
    private bool Conduit(List<BakedQuad> quads)
    {
        const string texture = "entity/conduit/base";
        if (!_entityPngs.ContainsKey(texture)) return false;
        Box(quads, new(5, 5, 5), new(11, 11, 11), 0, 0xFFFFFF, EntityFaces(texture, Unwrap(0, 0, 6, 6, 6), 32));
        return true;
    }

    // Cabeza de dragón: cráneo de 16 px y hocico (mandíbula superior e inferior) a escala 0,75.
    private bool DragonHead(List<BakedQuad> quads, BlockState state, bool wall)
    {
        const string texture = "entity/enderdragon/dragon";
        if (!_entityPngs.ContainsKey(texture)) return false;
        var head = EntityFaces(texture, Unwrap(112, 30, 16, 16, 16), 256);
        var upper = EntityFaces(texture, Unwrap(176, 44, 12, 5, 16), 256);
        var jaw = EntityFaces(texture, Unwrap(176, 65, 12, 4, 16), 256);
        float angle;
        float y0, z0;
        if (wall) { angle = FacingAngle(state.Properties.GetValueOrDefault("facing", "north")); y0 = 2; z0 = 0; }
        else
        {
            angle = (int.TryParse(state.Properties.GetValueOrDefault("rotation", "0"), out var r) ? r : 0) * 22.5f;
            y0 = 0; z0 = 2;
        }
        Box(quads, new(2, y0, z0), new(14, y0 + 12, z0 + 12), angle, 0xFFFFFF, head);
        Box(quads, new(3.5f, y0 + 4, z0 + 12), new(12.5f, y0 + 7.75f, z0 + 24), angle, 0xFFFFFF, upper);
        Box(quads, new(3.5f, y0 + 1, z0 + 12), new(12.5f, y0 + 4, z0 + 24), angle, 0xFFFFFF, jaw);
        return true;
    }

    // Estatua de gólem de cobre (postura de pie): piernas, cuerpo, brazos, cabeza con nariz y antena.
    private bool CopperGolemStatue(List<BakedQuad> quads, BlockState state, string name)
    {
        var n = name.StartsWith("waxed_", StringComparison.Ordinal) ? name["waxed_".Length..] : name;
        var stage = "";
        if (n.StartsWith("exposed_", StringComparison.Ordinal)) stage = "_exposed";
        else if (n.StartsWith("weathered_", StringComparison.Ordinal)) stage = "_weathered";
        else if (n.StartsWith("oxidized_", StringComparison.Ordinal)) stage = "_oxidized";
        var texture = "entity/copper_golem/copper_golem" + stage;
        if (!_entityPngs.ContainsKey(texture)) return false;
        float angle = FacingAngle(state.Properties.GetValueOrDefault("facing", "south"));
        void Part(float x0, float y0, float z0, float x1, float y1, float z1, int u, int v, int w, int h, int d) =>
            Box(quads, new(x0, y0, z0), new(x1, y1, z1), angle, 0xFFFFFF, EntityFaces(texture, Unwrap(u, v, w, h, d), 64));
        // Posturas (aproximadas con piezas rectas): de pie, sentada, corriendo y en estrella.
        var pose = state.Properties.GetValueOrDefault("copper_golem_pose", "standing");
        float lift = pose == "sitting" ? -4 : 0; // sentada: el cuerpo baja hasta el suelo
        switch (pose)
        {
            case "sitting": // piernas estiradas hacia delante
                Part(4, 0, 9, 8, 4, 14, 0, 27, 4, 5, 4);
                Part(8, 0, 9, 12, 4, 14, 16, 27, 4, 5, 4);
                break;
            case "running": // una pierna adelantada y otra atrasada
                Part(4, 0, 8, 8, 5, 12, 0, 27, 4, 5, 4);
                Part(8, 0, 4, 12, 5, 8, 16, 27, 4, 5, 4);
                break;
            case "star": // piernas abiertas
                Part(2, 0, 6, 6, 5, 10, 0, 27, 4, 5, 4);
                Part(10, 0, 6, 14, 5, 10, 16, 27, 4, 5, 4);
                break;
            default:
                Part(4, 0, 6, 8, 5, 10, 0, 27, 4, 5, 4);        // pierna derecha
                Part(8, 0, 6, 12, 5, 10, 16, 27, 4, 5, 4);      // pierna izquierda
                break;
        }
        Part(4, 5 + lift, 5, 12, 11 + lift, 11, 0, 15, 8, 6, 6);  // cuerpo
        switch (pose)
        {
            case "running": // un brazo hacia delante y otro hacia atrás, horizontales
                Part(1, 7, 8, 4, 11, 18, 36, 16, 3, 10, 4);
                Part(12, 7, -2, 15, 11, 8, 50, 16, 3, 10, 4);
                break;
            case "star": // brazos levantados
                Part(0, 11, 6, 3, 21, 10, 36, 16, 3, 10, 4);
                Part(13, 11, 6, 16, 21, 10, 50, 16, 3, 10, 4);
                break;
            default:
                Part(1, Math.Max(0, 1 + lift), 6, 4, 11 + lift, 10, 36, 16, 3, 10, 4);     // brazo derecho
                Part(12, Math.Max(0, 1 + lift), 6, 15, 11 + lift, 10, 50, 16, 3, 10, 4);   // brazo izquierdo
                break;
        }
        Part(4, 11 + lift, 3, 12, 16 + lift, 13, 0, 0, 8, 5, 10);     // cabeza
        Part(7, 10 + lift, 13, 9, 14 + lift, 15, 56, 0, 2, 4, 2);     // nariz
        Part(7, 16 + lift, 7, 9, 20 + lift, 9, 37, 8, 2, 4, 2);       // antena
        Part(6, 20 + lift, 6, 10, 24 + lift, 10, 37, 0, 4, 4, 4);     // bombilla de la antena
        return true;
    }
}
