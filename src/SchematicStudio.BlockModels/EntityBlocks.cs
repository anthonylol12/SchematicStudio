using System.Numerics;
using SchematicStudio.Core.Model;
using SkiaSharp;

namespace SchematicStudio.BlockModels;

/// <summary>
/// Bloques que Minecraft dibuja como entidad (sin modelo de bloque): cofres, cajas de shulker, cabezas, estandartes y
/// vasijas decoradas. Su forma se reconstruye con cajas y las texturas de entidad del .jar: cada cara toma su zona de la
/// textura (desplegado estándar de los modelos de entidad) y se copia a una tesela propia del atlas.
/// </summary>
public sealed partial class BlockModelLibrary
{
    private readonly Dictionary<string, byte[]> _entityPngs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SKBitmap?> _entityBitmaps = new(StringComparer.Ordinal);

    /// <summary>Aumenta cada vez que se añade una tesela (el visor vuelve a subir el atlas).</summary>
    public int AtlasVersion { get; private set; }

    private static readonly string[] EntityFolders =
        ["entity/chest/", "entity/shulker/", "entity/skeleton/", "entity/zombie/", "entity/creeper/", "entity/piglin/", "entity/banner/banner_base", "entity/decorated_pot/decorated_pot_"];

    private static bool IsEntityTextureNeeded(string name) =>
        name == "entity/player/wide/steve" || EntityFolders.Any(f => name.StartsWith(f, StringComparison.Ordinal));

    private static readonly Dictionary<string, uint> DyeColors = new(StringComparer.Ordinal)
    {
        ["white"] = 0xF9FFFE, ["orange"] = 0xF9801D, ["magenta"] = 0xC74EBD, ["light_blue"] = 0x3AB3DA,
        ["yellow"] = 0xFED83D, ["lime"] = 0x80C71F, ["pink"] = 0xF38BAA, ["gray"] = 0x474F52,
        ["light_gray"] = 0x9D9D97, ["cyan"] = 0x169C9C, ["purple"] = 0x8932B8, ["blue"] = 0x3C44AA,
        ["brown"] = 0x835432, ["green"] = 0x5E7C16, ["red"] = 0xB02E26, ["black"] = 0x1D1D21,
    };

    /// <summary>Zona de una textura de entidad (en píxeles de su tamaño de referencia) con giro opcional.</summary>
    private readonly record struct Region(string Texture, int X, int Y, int W, int H, int RefSize = 64, bool FlipV = false, bool Rotate90 = false);

    /// <summary>Desplegado estándar de una caja de modelo de entidad (texOffs u,v; tamaño w×h×d).</summary>
    private static Dictionary<string, (int X, int Y, int W, int H)> Unwrap(int u, int v, int w, int h, int d) => new()
    {
        ["-y"] = (u + d, v, w, d),
        ["+y"] = (u + d + w, v, w, d),
        ["west"] = (u, v + d, d, h),
        ["north"] = (u + d, v + d, w, h),
        ["east"] = (u + d + w, v + d, d, h),
        ["south"] = (u + d + w + d, v + d, w, h),
    };

    private BakedModel? EntityModel(BlockState state)
    {
        var name = state.Path;
        var quads = new List<BakedQuad>();
        if (name.EndsWith("chest", StringComparison.Ordinal) && ChestTexture(name) is { } chestTexture) Chest(quads, state, chestTexture);
        else if (name.EndsWith("shulker_box", StringComparison.Ordinal)) ShulkerBox(quads, state, name);
        else if (HeadTexture(name) is { } head) Head(quads, state, name, head);
        else if (name.EndsWith("_banner", StringComparison.Ordinal)) Banner(quads, state, name);
        else if (name == "decorated_pot") DecoratedPot(quads);
        else return null;
        return quads.Count == 0 ? null : new BakedModel { Quads = quads, Occludes = false, CullsSameBlock = false, BlockName = state.Name };
    }

    // ------------------------------------------------------------------ cofres

    private string? ChestTexture(string name)
    {
        var n = name.StartsWith("waxed_", StringComparison.Ordinal) ? name["waxed_".Length..] : name;
        var texture = n switch
        {
            "chest" => "normal",
            "trapped_chest" => "trapped",
            "ender_chest" => "ender",
            "copper_chest" => "copper",
            _ when n.EndsWith("_copper_chest", StringComparison.Ordinal) => "copper_" + n[..^"_copper_chest".Length],
            _ => null,
        };
        return texture is not null && _entityPngs.ContainsKey("entity/chest/" + texture) ? "entity/chest/" + texture : null;
    }

    private void Chest(List<BakedQuad> quads, BlockState state, string texture)
    {
        // Modelo del cofre con Y hacia arriba: las zonas laterales están guardadas boca abajo; la tapa mira al sur (cerrojo).
        var type = state.Properties.GetValueOrDefault("type", "single");
        float x0 = type == "left" ? 0 : 1, x1 = type == "right" ? 16 : 15; // el doble se une con su pareja
        float angle = FacingAngle(state.Properties.GetValueOrDefault("facing", "north"));
        var lid = Unwrap(0, 0, 14, 5, 14);
        var bottom = Unwrap(0, 19, 14, 10, 14);
        var lockUv = Unwrap(0, 0, 2, 4, 1);
        Box(quads, new(x0, 0, 1), new(x1, 10, 15), angle, 0xFFFFFF, Faces6(texture, bottom, flipSides: true, top: "+y", bottomKey: "-y"));
        Box(quads, new(x0, 9, 1), new(x1, 14, 15), angle, 0xFFFFFF, Faces6(texture, lid, flipSides: true, top: "+y", bottomKey: "-y"));
        if (type != "right")
        {
            float lx = type == "left" ? -1 : 7;
            Box(quads, new(lx, 7, 15), new(lx + 2, 11, 16), angle, 0xFFFFFF, Faces6(texture, lockUv, flipSides: true, top: "+y", bottomKey: "-y"));
        }
    }

    // ------------------------------------------------------------------ cajas de shulker

    private void ShulkerBox(List<BakedQuad> quads, BlockState state, string name)
    {
        var color = name == "shulker_box" ? "" : "_" + name[..^"_shulker_box".Length];
        var texture = "entity/shulker/shulker" + color;
        if (!_entityPngs.ContainsKey(texture)) return;
        // Modelo con Y hacia abajo: «-y» es la cara de arriba. Tapa (16×12×16) sobre la base (16×8×16).
        var lid = Faces6(texture, Unwrap(0, 0, 16, 12, 16), flipSides: false, top: "-y", bottomKey: "+y");
        var bottom = Faces6(texture, Unwrap(0, 28, 16, 8, 16), flipSides: false, top: "-y", bottomKey: "+y");
        var rot = state.Properties.GetValueOrDefault("facing", "up") switch
        {
            "down" => new ModelRef("", 180, 0, 0),
            "north" => new ModelRef("", 90, 0, 0),
            "south" => new ModelRef("", 90, 180, 0),
            "east" => new ModelRef("", 90, 90, 0),
            "west" => new ModelRef("", 90, 270, 0),
            _ => new ModelRef("", 0, 0, 0),
        };
        Box(quads, new(0, 0, 0), new(16, 8, 16), 0, 0xFFFFFF, bottom, rot);
        Box(quads, new(0, 4, 0), new(16, 16, 16), 0, 0xFFFFFF, lid, rot);
    }

    // ------------------------------------------------------------------ cabezas

    private string? HeadTexture(string name)
    {
        var texture = name switch
        {
            "skeleton_skull" or "skeleton_wall_skull" => "entity/skeleton/skeleton",
            "wither_skeleton_skull" or "wither_skeleton_wall_skull" => "entity/skeleton/wither_skeleton",
            "zombie_head" or "zombie_wall_head" => "entity/zombie/zombie",
            "creeper_head" or "creeper_wall_head" => "entity/creeper/creeper",
            "player_head" or "player_wall_head" => "entity/player/wide/steve",
            "piglin_head" or "piglin_wall_head" => "entity/piglin/piglin",
            _ => null,
        };
        return texture is not null && _entityPngs.ContainsKey(texture) ? texture : null;
    }

    private void Head(List<BakedQuad> quads, BlockState state, string name, string texture)
    {
        bool piglin = name.StartsWith("piglin", StringComparison.Ordinal);
        int w = piglin ? 10 : 8;
        // Modelo con Y hacia abajo: «-y» arriba; la cara está en la zona «north» y se dibuja hacia delante (sur del modelo).
        var uv = Unwrap(0, 0, w, 8, 8);
        var faces = new Dictionary<Face, Region>
        {
            [Face.Up] = R(texture, uv["-y"]), [Face.Down] = R(texture, uv["+y"]),
            [Face.South] = R(texture, uv["north"]), [Face.North] = R(texture, uv["south"]),
            [Face.West] = R(texture, uv["west"]), [Face.East] = R(texture, uv["east"]),
        };
        float half = w / 2f;
        if (name.Contains("_wall_", StringComparison.Ordinal))
            Box(quads, new(8 - half, 4, 0), new(8 + half, 12, 8), FacingAngle(state.Properties.GetValueOrDefault("facing", "north")), 0xFFFFFF, faces);
        else
        {
            int rotation = int.TryParse(state.Properties.GetValueOrDefault("rotation", "0"), out var r) ? r : 0;
            Box(quads, new(8 - half, 0, 4), new(8 + half, 8, 12), rotation * 22.5f, 0xFFFFFF, faces);
        }
    }

    // ------------------------------------------------------------------ estandartes

    private void Banner(List<BakedQuad> quads, BlockState state, string name)
    {
        const string texture = "entity/banner/banner_base";
        if (!_entityPngs.ContainsKey(texture)) return;
        bool wall = name.EndsWith("_wall_banner", StringComparison.Ordinal);
        var color = name[..^(wall ? "_wall_banner" : "_banner").Length];
        uint tint = DyeColors.TryGetValue(color, out var dye) ? dye : 0xFFFFFFu;
        var flagUv = Unwrap(0, 0, 20, 40, 1);
        var poleUv = Unwrap(44, 0, 2, 42, 2);
        var barUv = Unwrap(0, 42, 20, 2, 2);
        var flag = new Dictionary<Face, Region>
        {
            [Face.South] = R(texture, flagUv["north"]), [Face.North] = R(texture, flagUv["south"]),
            [Face.West] = R(texture, flagUv["west"]), [Face.East] = R(texture, flagUv["east"]),
            [Face.Up] = R(texture, flagUv["-y"]), [Face.Down] = R(texture, flagUv["+y"]),
        };
        var pole = Sides(texture, poleUv);
        var bar = Sides(texture, barUv);
        // Escala 2/3 del modelo: tela de 13,3 × 26,7 píxeles.
        if (wall)
        {
            float angle = FacingAngle(state.Properties.GetValueOrDefault("facing", "north"));
            Box(quads, new(1.33f, 14.67f, 0), new(14.67f, 16, 1.33f), angle, 0xFFFFFF, bar);
            Box(quads, new(1.33f, -10.67f, 1.33f), new(14.67f, 14.67f, 2f), angle, tint, flag);
        }
        else
        {
            int rotation = int.TryParse(state.Properties.GetValueOrDefault("rotation", "0"), out var r) ? r : 0;
            float angle = rotation * 22.5f;
            Box(quads, new(7.33f, 0, 7.33f), new(8.67f, 28, 8.67f), angle, 0xFFFFFF, pole);
            Box(quads, new(1.33f, 26.67f, 7.33f), new(14.67f, 28, 8.67f), angle, 0xFFFFFF, bar);
            Box(quads, new(1.33f, 1.33f, 8.67f), new(14.67f, 26.67f, 9.33f), angle, tint, flag);
        }
    }

    // ------------------------------------------------------------------ vasija decorada

    private void DecoratedPot(List<BakedQuad> quads)
    {
        const string side = "entity/decorated_pot/decorated_pot_side", @base = "entity/decorated_pot/decorated_pot_base";
        if (!_entityPngs.ContainsKey(side) || !_entityPngs.ContainsKey(@base)) return;
        var body = new Dictionary<Face, Region>
        {
            [Face.North] = new(side, 1, 0, 14, 16, 16), [Face.South] = new(side, 1, 0, 14, 16, 16),
            [Face.West] = new(side, 1, 0, 14, 16, 16), [Face.East] = new(side, 1, 0, 14, 16, 16),
            [Face.Up] = new(@base, 0, 13, 14, 14, 32), [Face.Down] = new(@base, 14, 13, 14, 14, 32),
        };
        var neckUv = Unwrap(0, 0, 8, 3, 8);
        var neck = new Dictionary<Face, Region>
        {
            [Face.North] = R(@base, neckUv["north"], 32), [Face.South] = R(@base, neckUv["south"], 32),
            [Face.West] = R(@base, neckUv["west"], 32), [Face.East] = R(@base, neckUv["east"], 32),
            [Face.Up] = R(@base, neckUv["-y"], 32),
        };
        Box(quads, new(1, 0, 1), new(15, 16, 15), 0, 0xFFFFFF, body);
        Box(quads, new(4, 16, 4), new(12, 19, 12), 0, 0xFFFFFF, neck);
    }

    // ------------------------------------------------------------------ utilidades

    private static Region R(string texture, (int X, int Y, int W, int H) r, int refSize = 64, bool flipV = false) =>
        new(texture, r.X, r.Y, r.W, r.H, refSize, flipV);

    /// <summary>Las 6 caras de una caja desplegada; el frente (cerrojo, cara) es la zona «south» y mira al sur del modelo.</summary>
    private static Dictionary<Face, Region> Faces6(string texture, Dictionary<string, (int X, int Y, int W, int H)> uv, bool flipSides, string top, string bottomKey) => new()
    {
        [Face.Up] = R(texture, uv[top], flipV: flipSides),
        [Face.Down] = R(texture, uv[bottomKey], flipV: flipSides),
        [Face.North] = R(texture, uv["north"], flipV: flipSides),
        [Face.South] = R(texture, uv["south"], flipV: flipSides),
        [Face.West] = R(texture, uv["west"], flipV: flipSides),
        [Face.East] = R(texture, uv["east"], flipV: flipSides),
    };

    private static Dictionary<Face, Region> Sides(string texture, Dictionary<string, (int X, int Y, int W, int H)> uv) => new()
    {
        [Face.North] = R(texture, uv["north"]), [Face.South] = R(texture, uv["south"]),
        [Face.West] = R(texture, uv["west"]), [Face.East] = R(texture, uv["east"]),
        [Face.Up] = R(texture, uv["-y"]), [Face.Down] = R(texture, uv["+y"]),
    };

    /// <summary>Ángulo (giro horario visto desde arriba) que lleva el frente del modelo (sur) a la orientación dada.</summary>
    private static float FacingAngle(string facing) => facing switch
    {
        "west" => 90,
        "north" => 180,
        "east" => 270,
        _ => 0,
    };

    /// <summary>Tesela con la zona indicada de una textura de entidad, reescalada a 16×16 (se crea una sola vez).</summary>
    private int RegionTile(Region r)
    {
        var key = $"{r.Texture}#{r.X},{r.Y},{r.W},{r.H}{(r.FlipV ? "v" : "")}";
        if (_tiles.TryGetValue(key, out var existing)) return existing;
        if (!_entityBitmaps.TryGetValue(r.Texture, out var bmp))
        {
            bmp = _entityPngs.TryGetValue(r.Texture, out var png) ? SKBitmap.Decode(png) : null;
            _entityBitmaps[r.Texture] = bmp;
        }
        if (bmp is null || r.W <= 0 || r.H <= 0) return -1;
        float scale = bmp.Width / (float)r.RefSize;
        return AddTile(key, (x, y) =>
        {
            int sx = (int)((r.X + (x + 0.5f) * r.W / TileSize) * scale);
            float fy = (y + 0.5f) * r.H / TileSize;
            int sy = (int)((r.Y + (r.FlipV ? r.H - fy : fy)) * scale);
            return bmp.GetPixel(Math.Clamp(sx, 0, bmp.Width - 1), Math.Clamp(sy, 0, bmp.Height - 1));
        });
    }

    /// <summary>Caja (coordenadas de 0 a 16) girada <paramref name="angle"/> grados alrededor del centro y, opcionalmente, con un giro de blockstate.</summary>
    private void Box(List<BakedQuad> quads, Vector3 from, Vector3 to, float angle, uint tint, Dictionary<Face, Region> faces, ModelRef? rot = null)
    {
        float rad = angle * MathF.PI / 180f, cos = MathF.Cos(rad), sin = MathF.Sin(rad);
        Vector3 Turn(Vector3 p, bool direction)
        {
            var c = direction ? Vector3.Zero : new Vector3(8, 8, 8);
            float x = p.X - c.X, z = p.Z - c.Z;
            var q = new Vector3(c.X + x * cos - z * sin, p.Y, c.Z + x * sin + z * cos);
            if (rot is { } r) q = direction ? RotateDirection(q, r) : RotateBlock(q, r);
            return q;
        }
        foreach (var (face, region) in faces)
        {
            int tile = RegionTile(region);
            if (tile < 0) continue;
            var corners = Corners(face, from, to);
            var uv = DefaultUv(face, Vector3.Zero, new Vector3(16)); // tesela completa con la orientación estándar
            quads.Add(new BakedQuad
            {
                Positions = corners.Select(p => Turn(p, false) / 16f).ToArray(),
                Uvs = [new Vector2(uv[0], uv[1]) / 16f, new Vector2(uv[0], uv[3]) / 16f, new Vector2(uv[2], uv[3]) / 16f, new Vector2(uv[2], uv[1]) / 16f],
                Tile = tile,
                Normal = Faces.FromVector(Turn(Faces.ToVector(face), true)),
                Tint = tint,
                Kind = KindOf(tile),
            });
        }
    }
}
