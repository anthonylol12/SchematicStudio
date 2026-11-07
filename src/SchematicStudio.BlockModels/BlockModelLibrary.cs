using System.Collections.Concurrent;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using SchematicStudio.Core.Model;
using SkiaSharp;

namespace SchematicStudio.BlockModels;

/// <summary>
/// Modelos y texturas de bloque leídos del .jar oficial de Minecraft instalado (solo lectura y solo en memoria:
/// no se copia ni se guarda ningún recurso del juego). Interpreta los blockstates (variantes y multipart con
/// condiciones), la cadena de modelos «parent», los elementos con sus caras, coordenadas de textura, rotaciones de
/// elemento y de bloque, y prepara un atlas de texturas de 16×16 para el visor.
/// </summary>
public sealed partial class BlockModelLibrary
{
    public const int TileSize = 16;
    public const int AtlasTilesPerRow = 64;
    public const int AtlasSize = TileSize * AtlasTilesPerRow; // 1024 × 1024 → hasta 4096 texturas
    private const int MaxTiles = AtlasTilesPerRow * AtlasTilesPerRow;

    private readonly Dictionary<string, JsonElement> _blockstates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonElement> _models = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _tiles = new(StringComparer.Ordinal);
    private readonly List<TextureKind> _tileKinds = new();
    private readonly ConcurrentDictionary<BlockState, BakedModel?> _cache = new();
    private readonly ConcurrentDictionary<string, ResolvedModel?> _resolved = new(StringComparer.Ordinal);

    private BlockModelLibrary(string source) => Source = source;

    /// <summary>Atlas RGBA (AtlasSize × AtlasSize, filas de arriba abajo).</summary>
    public byte[] AtlasPixels { get; } = new byte[AtlasSize * AtlasSize * 4];
    public int TileCount => _tileKinds.Count;
    public int BlockStateCount => _blockstates.Count;
    public int ModelCount => _models.Count;
    /// <summary>Nombre del .jar del que se han leído los modelos (p. ej. «26.3.jar»).</summary>
    public string Source { get; }

    public int TileOf(string texture) => _tiles.TryGetValue(StripNamespace(texture), out var t) ? t : -1;
    public TextureKind KindOf(int tile) => tile >= 0 && tile < _tileKinds.Count ? _tileKinds[tile] : TextureKind.Solid;

    // ------------------------------------------------------------------ carga

    public static BlockModelLibrary Load(string jarPath, CancellationToken ct = default)
    {
        using var zip = ZipFile.OpenRead(jarPath);
        return Load(zip, Path.GetFileName(jarPath), ct);
    }

    public static BlockModelLibrary Load(ZipArchive zip, string source, CancellationToken ct = default)
    {
        var lib = new BlockModelLibrary(source);
        const string bs = "assets/minecraft/blockstates/", models = "assets/minecraft/models/", tex = "assets/minecraft/textures/";
        foreach (var e in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var name = e.FullName;
            try
            {
                if (name.StartsWith(bs, StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal))
                    lib._blockstates[name[bs.Length..^5]] = ParseJson(e);
                else if (name.StartsWith(models, StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal))
                    lib._models[name[models.Length..^5]] = ParseJson(e);
                else if (name.StartsWith(tex + "block/", StringComparison.Ordinal) && name.EndsWith(".png", StringComparison.Ordinal))
                    lib.AddTexture(name[tex.Length..^4], e);
                else if (name.StartsWith(tex + "entity/", StringComparison.Ordinal) && name.EndsWith(".png", StringComparison.Ordinal) && IsEntityTextureNeeded(name[tex.Length..^4]))
                    lib._entityPngs[name[tex.Length..^4]] = ReadBytes(e);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                // Recurso que no se puede interpretar: ese bloque usará la caja de color.
            }
        }
        return lib;
    }

    private static JsonElement ParseJson(ZipArchiveEntry e)
    {
        using var s = e.Open();
        using var doc = JsonDocument.Parse(s);
        return doc.RootElement.Clone();
    }

    private static byte[] ReadBytes(ZipArchiveEntry entry)
    {
        using var ms = new MemoryStream();
        using (var s = entry.Open()) s.CopyTo(ms);
        return ms.ToArray();
    }

    private void AddTexture(string name, ZipArchiveEntry entry)
    {
        if (_tileKinds.Count >= MaxTiles) return;
        using var bitmap = SKBitmap.Decode(ReadBytes(entry));
        if (bitmap is null || bitmap.Width == 0) return;
        // Las texturas animadas son tiras verticales: se usa el primer fotograma (cuadrado superior).
        int frame = Math.Min(bitmap.Width, bitmap.Height);
        AddTile(name, (x, y) => bitmap.GetPixel(x * frame / TileSize, y * frame / TileSize));
    }

    /// <summary>Añade una tesela de 16×16 al atlas a partir de una función de muestreo; devuelve su número o −1 si el atlas está lleno.</summary>
    private int AddTile(string name, Func<int, int, SKColor> sample)
    {
        lock (_tileKinds)
        {
        if (_tiles.TryGetValue(name, out var existing)) return existing;
        if (_tileKinds.Count >= MaxTiles) return -1;
        int tile = _tileKinds.Count;
        int ox = (tile % AtlasTilesPerRow) * TileSize, oy = (tile / AtlasTilesPerRow) * TileSize;
        bool cutout = false, translucent = false;
        for (int y = 0; y < TileSize; y++)
        for (int x = 0; x < TileSize; x++)
        {
            var c = sample(x, y);
            int i = ((oy + y) * AtlasSize + ox + x) * 4;
            AtlasPixels[i] = c.Red; AtlasPixels[i + 1] = c.Green; AtlasPixels[i + 2] = c.Blue; AtlasPixels[i + 3] = c.Alpha;
            if (c.Alpha == 0) cutout = true;
            else if (c.Alpha < 250) translucent = true;
        }
        _tiles[name] = tile;
        _tileKinds.Add(translucent ? TextureKind.Translucent : cutout ? TextureKind.Cutout : TextureKind.Solid);
        AtlasVersion++;
        return tile;
        }
    }

    // ------------------------------------------------------------------ modelo de un estado

    /// <summary>Modelo de un estado de bloque, o null si se dibuja con el renderizador de entidades (cofres, carteles…) o no se conoce.</summary>
    public BakedModel? Get(BlockState state) => _cache.GetOrAdd(state, Bake);

    private BakedModel? Bake(BlockState state)
    {
        if (state.Namespace != "minecraft" || state.IsEmpty) return null;
        var block = state.Path;
        if (block is "water" or "bubble_column" or "lava") return Fluid(state, block == "lava" ? "lava" : "water");
        if (!_blockstates.TryGetValue(block, out var blockstate)) return EntityModel(state);

        var quads = new List<BakedQuad>();
        bool fullCube = false;
        var refs = ModelRefs(blockstate, state).ToList();
        foreach (var r in refs)
        {
            if (Resolve(r.Model) is not { Elements.Count: > 0 } model) continue;
            bool single = refs.Count == 1 && model.Elements.Count == 1;
            fullCube |= single && model.Elements[0].IsFullCube;
            AddModel(quads, model, r, state, allowMerge: single);
        }
        if (quads.Count == 0) return EntityModel(state);

        // Oculta a sus vecinos si cada uno de sus 6 lados tiene una cara opaca que lo cubre entero (la hierba también:
        // su capa lateral recortada va encima del cubo).
        bool occludes = Enumerable.Range(0, 6).All(i => quads.Any(q => q.CullFace == (Face)i && q.Kind == TextureKind.Solid && CoversFace(q)));
        bool sameBlock = fullCube || block.EndsWith("_leaves", StringComparison.Ordinal);
        return new BakedModel { Quads = quads, Occludes = occludes, CullsSameBlock = sameBlock, BlockName = state.Name };
    }

    private readonly record struct ModelRef(string Model, int X, int Y, int Z);

    /// <summary>Modelos que aplica el blockstate a este estado (una variante, o varias partes en multipart).</summary>
    private static IEnumerable<ModelRef> ModelRefs(JsonElement blockstate, BlockState state)
    {
        if (blockstate.TryGetProperty("variants", out var variants))
        {
            JsonElement? chosen = null;
            foreach (var v in variants.EnumerateObject())
            {
                if (VariantMatches(v.Name, state)) { chosen = v.Value; break; }
                chosen ??= v.Value; // si ninguna coincide (estado incompleto), la primera
            }
            if (chosen is { } c && RefOf(c) is { } r) yield return r;
        }
        if (blockstate.TryGetProperty("multipart", out var parts))
        {
            foreach (var part in parts.EnumerateArray())
            {
                if (part.TryGetProperty("when", out var when) && !WhenMatches(when, state)) continue;
                if (part.TryGetProperty("apply", out var apply) && RefOf(apply) is { } r) yield return r;
            }
        }
    }

    private static ModelRef? RefOf(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Array) e = e.EnumerateArray().FirstOrDefault();
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("model", out var m) || m.GetString() is not { } model) return null;
        static int Angle(JsonElement o, string k) => o.TryGetProperty(k, out var a) && a.TryGetInt32(out var v) ? v : 0;
        return new ModelRef(StripNamespace(model), Angle(e, "x"), Angle(e, "y"), Angle(e, "z"));
    }

    private static bool VariantMatches(string key, BlockState state)
    {
        if (key.Length == 0) return true;
        foreach (var pair in key.Split(','))
        {
            int eq = pair.IndexOf('=');
            if (eq < 0) continue;
            if (!state.Properties.TryGetValue(pair[..eq], out var v) || v != pair[(eq + 1)..]) return false;
        }
        return true;
    }

    private static bool WhenMatches(JsonElement when, BlockState state)
    {
        foreach (var p in when.EnumerateObject())
        {
            if (p.Name == "OR" && p.Value.ValueKind == JsonValueKind.Array)
            {
                if (!p.Value.EnumerateArray().Any(sub => WhenMatches(sub, state))) return false;
                continue;
            }
            if (p.Name == "AND" && p.Value.ValueKind == JsonValueKind.Array)
            {
                if (!p.Value.EnumerateArray().All(sub => WhenMatches(sub, state))) return false;
                continue;
            }
            var expected = p.Value.ValueKind switch
            {
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                JsonValueKind.String => p.Value.GetString()!,
                _ => p.Value.ToString(),
            };
            bool negate = expected.StartsWith('!');
            if (negate) expected = expected[1..];
            state.Properties.TryGetValue(p.Name, out var actual);
            bool match = actual is not null && expected.Split('|').Contains(actual);
            if (match == negate) return false;
        }
        return true;
    }

    // ------------------------------------------------------------------ modelos con «parent»

    private sealed record ResolvedModel(IReadOnlyList<Element> Elements, IReadOnlyDictionary<string, string> Textures);

    private sealed record Element(Vector3 From, Vector3 To, IReadOnlyDictionary<Face, ElementFace> Faces, bool Shade, ElementRotation? Rotation)
    {
        public bool IsFullCube => From == Vector3.Zero && To == new Vector3(16) && Rotation is null && Faces.Count == 6;
    }

    private sealed record ElementFace(string Texture, float[]? Uv, Face? CullFace, int Rotation, bool Tinted);

    private sealed record ElementRotation(Vector3 Origin, Vector3 Axis, float Angle, bool Rescale);

    private ResolvedModel? Resolve(string model) => _resolved.GetOrAdd(model, ResolveCore);

    private ResolvedModel? ResolveCore(string model)
    {
        var textures = new Dictionary<string, string>(StringComparer.Ordinal);
        JsonElement? elements = null;
        string? current = model;
        for (int depth = 0; depth < 24 && current is not null; depth++)
        {
            if (!_models.TryGetValue(current, out var m)) break;
            if (m.TryGetProperty("textures", out var tex) && tex.ValueKind == JsonValueKind.Object)
                foreach (var t in tex.EnumerateObject())
                {
                    if (t.Value.ValueKind == JsonValueKind.String) textures.TryAdd(t.Name, t.Value.GetString()!);
                    else if (t.Value.ValueKind == JsonValueKind.Object && t.Value.TryGetProperty("sprite", out var sp) && sp.GetString() is { } sprite)
                        textures.TryAdd(t.Name, sprite); // formato 26.x
                }
            if (elements is null && m.TryGetProperty("elements", out var el) && el.ValueKind == JsonValueKind.Array) elements = el;
            current = m.TryGetProperty("parent", out var parent) && parent.GetString() is { } p ? StripNamespace(p) : null;
        }
        if (elements is not { } elementsJson) return new ResolvedModel([], textures);

        var list = new List<Element>();
        foreach (var e in elementsJson.EnumerateArray())
        {
            if (!e.TryGetProperty("from", out var from) || !e.TryGetProperty("to", out var to) || !e.TryGetProperty("faces", out var facesJson)) continue;
            var faces = new Dictionary<Face, ElementFace>();
            foreach (var f in facesJson.EnumerateObject())
            {
                if (!f.Value.TryGetProperty("texture", out var texRef) || texRef.GetString() is not { } texture) continue;
                float[]? uv = f.Value.TryGetProperty("uv", out var uvJson) && uvJson.ValueKind == JsonValueKind.Array && uvJson.GetArrayLength() == 4
                    ? uvJson.EnumerateArray().Select(x => x.GetSingle()).ToArray() : null;
                Face? cull = f.Value.TryGetProperty("cullface", out var c) && c.GetString() is { } cs ? Faces.FromName(cs) : null;
                int rot = f.Value.TryGetProperty("rotation", out var r) && r.TryGetInt32(out var rv) ? rv : 0;
                faces[Faces.FromName(f.Name)] = new ElementFace(texture, uv, cull, rot, f.Value.TryGetProperty("tintindex", out _));
            }
            ElementRotation? rotation = null;
            if (e.TryGetProperty("rotation", out var rj) && rj.ValueKind == JsonValueKind.Object)
            {
                var origin = rj.TryGetProperty("origin", out var o) ? Vec(o) : new Vector3(8);
                bool rescale = rj.TryGetProperty("rescale", out var rs) && rs.ValueKind == JsonValueKind.True;
                if (rj.TryGetProperty("axis", out var axis) && rj.TryGetProperty("angle", out var angle) && angle.GetSingle() != 0)
                    rotation = new ElementRotation(origin, axis.GetString() switch { "x" => Vector3.UnitX, "z" => Vector3.UnitZ, _ => Vector3.UnitY }, angle.GetSingle(), rescale);
            }
            list.Add(new Element(Vec(from), Vec(to), faces, !e.TryGetProperty("shade", out var sh) || sh.ValueKind != JsonValueKind.False, rotation));
        }
        return new ResolvedModel(list, textures);
    }

    private static Vector3 Vec(JsonElement a)
    {
        var v = a.EnumerateArray().Select(x => x.GetSingle()).ToArray();
        return new Vector3(v[0], v[1], v[2]);
    }

    private int ResolveTexture(string reference, IReadOnlyDictionary<string, string> textures)
    {
        var value = reference;
        // Desde 26.x la referencia puede omitir «#» («"texture": "all"»).
        if (!value.StartsWith('#') && textures.ContainsKey(value)) value = "#" + value;
        for (int i = 0; i < 10 && value.StartsWith('#'); i++)
            if (!textures.TryGetValue(value[1..], out value!)) return -1;
        return value.StartsWith('#') ? -1 : TileOf(value);
    }

    // ------------------------------------------------------------------ caras

    private static bool CoversFace(BakedQuad q)
    {
        var min = Vector3.Min(Vector3.Min(q.Positions[0], q.Positions[1]), Vector3.Min(q.Positions[2], q.Positions[3]));
        var max = Vector3.Max(Vector3.Max(q.Positions[0], q.Positions[1]), Vector3.Max(q.Positions[2], q.Positions[3]));
        var size = max - min;
        const float e = 1e-4f;
        return q.CullFace switch
        {
            Face.West or Face.East => size.Y > 1 - e && size.Z > 1 - e,
            Face.Down or Face.Up => size.X > 1 - e && size.Z > 1 - e,
            _ => size.X > 1 - e && size.Y > 1 - e,
        };
    }

    private void AddModel(List<BakedQuad> quads, ResolvedModel model, ModelRef r, BlockState state, bool allowMerge)
    {
        bool rotated = r.X != 0 || r.Y != 0 || r.Z != 0;
        uint tint = TintFor(state);
        foreach (var el in model.Elements)
        {
            foreach (var (face, f) in el.Faces)
            {
                int tile = ResolveTexture(f.Texture, model.Textures);
                if (tile < 0) continue;
                var corners = Corners(face, el.From, el.To);
                var uv = f.Uv ?? DefaultUv(face, el.From, el.To);
                var uvs = new Vector2[4];
                var baseUv = new[] { new Vector2(uv[0], uv[1]), new Vector2(uv[0], uv[3]), new Vector2(uv[2], uv[3]), new Vector2(uv[2], uv[1]) };
                int shift = ((f.Rotation / 90) % 4 + 4) % 4;
                for (int i = 0; i < 4; i++) uvs[i] = baseUv[(i + shift) % 4] / 16f;

                var positions = new Vector3[4];
                for (int i = 0; i < 4; i++)
                {
                    var p = corners[i];
                    if (el.Rotation is { } er) p = RotateElement(p, er);
                    p = RotateBlock(p, r);
                    positions[i] = p / 16f;
                }
                var normal = Faces.FromVector(RotateDirection(Faces.ToVector(face), r));
                Face? cull = f.CullFace is { } cf ? Faces.FromVector(RotateDirection(Faces.ToVector(cf), r)) : null;
                bool mergeable = allowMerge && !rotated && el.IsFullCube && f.Rotation == 0 && f.CullFace == face &&
                                 (f.Uv is null || f.Uv.SequenceEqual(new float[] { 0, 0, 16, 16 }));
                quads.Add(new BakedQuad
                {
                    Positions = positions, Uvs = uvs, Tile = tile, CullFace = cull, Normal = normal, Shade = el.Shade,
                    Tint = f.Tinted ? tint : 0xFFFFFF, Kind = KindOf(tile), Mergeable = mergeable,
                });
            }
        }
    }

    // Vértices de cada cara en el orden de Minecraft (arriba-izquierda, abajo-izquierda, abajo-derecha, arriba-derecha de la textura).
    private static Vector3[] Corners(Face face, Vector3 f, Vector3 t) => face switch
    {
        Face.Down => [new(f.X, f.Y, t.Z), new(f.X, f.Y, f.Z), new(t.X, f.Y, f.Z), new(t.X, f.Y, t.Z)],
        Face.Up => [new(f.X, t.Y, f.Z), new(f.X, t.Y, t.Z), new(t.X, t.Y, t.Z), new(t.X, t.Y, f.Z)],
        Face.North => [new(t.X, t.Y, f.Z), new(t.X, f.Y, f.Z), new(f.X, f.Y, f.Z), new(f.X, t.Y, f.Z)],
        Face.South => [new(f.X, t.Y, t.Z), new(f.X, f.Y, t.Z), new(t.X, f.Y, t.Z), new(t.X, t.Y, t.Z)],
        Face.West => [new(f.X, t.Y, f.Z), new(f.X, f.Y, f.Z), new(f.X, f.Y, t.Z), new(f.X, t.Y, t.Z)],
        _ => [new(t.X, t.Y, t.Z), new(t.X, f.Y, t.Z), new(t.X, f.Y, f.Z), new(t.X, t.Y, f.Z)],
    };

    private static float[] DefaultUv(Face face, Vector3 f, Vector3 t) => face switch
    {
        Face.Down => [f.X, 16 - t.Z, t.X, 16 - f.Z],
        Face.Up => [f.X, f.Z, t.X, t.Z],
        Face.North => [16 - t.X, 16 - t.Y, 16 - f.X, 16 - f.Y],
        Face.South => [f.X, 16 - t.Y, t.X, 16 - f.Y],
        Face.West => [f.Z, 16 - t.Y, t.Z, 16 - f.Y],
        _ => [16 - t.Z, 16 - t.Y, 16 - f.Z, 16 - f.Y],
    };

    private static Vector3 RotateElement(Vector3 p, ElementRotation r)
    {
        float rad = r.Angle * MathF.PI / 180f;
        var q = Quaternion.CreateFromAxisAngle(r.Axis, rad);
        var d = Vector3.Transform(p - r.Origin, q);
        if (r.Rescale)
        {
            float s = 1f / MathF.Cos(MathF.Abs(rad));
            d = new Vector3(r.Axis.X != 0 ? d.X : d.X * s, r.Axis.Y != 0 ? d.Y : d.Y * s, r.Axis.Z != 0 ? d.Z : d.Z * s);
        }
        return d + r.Origin;
    }

    /// <summary>Giro del blockstate alrededor del centro del bloque: primero X, luego Y (como Minecraft).</summary>
    private static Vector3 RotateBlock(Vector3 p, ModelRef r)
    {
        for (int i = 0; i < Steps(r.X); i++) p = new Vector3(p.X, p.Z, 16 - p.Y);
        for (int i = 0; i < Steps(r.Y); i++) p = new Vector3(16 - p.Z, p.Y, p.X);
        for (int i = 0; i < Steps(r.Z); i++) p = new Vector3(16 - p.Y, p.X, p.Z);
        return p;
    }

    private static Vector3 RotateDirection(Vector3 d, ModelRef r)
    {
        for (int i = 0; i < Steps(r.X); i++) d = new Vector3(d.X, d.Z, -d.Y);
        for (int i = 0; i < Steps(r.Y); i++) d = new Vector3(-d.Z, d.Y, d.X);
        for (int i = 0; i < Steps(r.Z); i++) d = new Vector3(-d.Y, d.X, d.Z);
        return d;
    }

    private static int Steps(int angle) => ((angle / 90) % 4 + 4) % 4;

    // ------------------------------------------------------------------ fluidos y tintes

    private BakedModel? Fluid(BlockState state, string fluid)
    {
        int tile = TileOf($"block/{fluid}_still");
        if (tile < 0) return null;
        int level = state.Properties.TryGetValue("level", out var l) && int.TryParse(l, out var lv) ? lv : 0;
        float top = fluid == "lava" || level == 0 || level >= 8 ? 14f / 16f : Math.Max(2, 8 - level) * 14f / 16f / 8f;
        uint tint = fluid == "water" ? 0x3F76E4u : 0xFFFFFFu;
        var kind = fluid == "water" ? TextureKind.Translucent : KindOf(tile);
        var quads = new List<BakedQuad>();
        for (int f = 0; f < 6; f++)
        {
            var face = (Face)f;
            var corners = Corners(face, Vector3.Zero, new Vector3(16, top * 16, 16));
            var uv = DefaultUv(face, Vector3.Zero, new Vector3(16, top * 16, 16));
            quads.Add(new BakedQuad
            {
                Positions = corners.Select(c => c / 16f).ToArray(),
                Uvs = [new Vector2(uv[0], uv[1]) / 16f, new Vector2(uv[0], uv[3]) / 16f, new Vector2(uv[2], uv[3]) / 16f, new Vector2(uv[2], uv[1]) / 16f],
                Tile = tile, CullFace = face, Normal = face, Tint = tint, Kind = kind,
            });
        }
        return new BakedModel { Quads = quads, Occludes = false, CullsSameBlock = true, BlockName = state.Name };
    }

    // Colores de bioma por defecto (llanuras); solo para los bloques cuyo tinte se conoce con seguridad.
    private const uint Grass = 0x91BD59, Foliage = 0x77AB2F, Water = 0x3F76E4;

    private static uint TintFor(BlockState state) => state.Path switch
    {
        "grass_block" or "short_grass" or "tall_grass" or "fern" or "large_fern" or "sugar_cane" or "potted_fern" or "pink_petals" or "bush" => Grass,
        "oak_leaves" or "jungle_leaves" or "acacia_leaves" or "dark_oak_leaves" or "mangrove_leaves" or "vine" => Foliage,
        "spruce_leaves" => 0x619961,
        "birch_leaves" => 0x80A755,
        "lily_pad" => 0x208030,
        "water_cauldron" or "bubble_column" => Water,
        "attached_melon_stem" or "attached_pumpkin_stem" => 0xE0C71C,
        "melon_stem" or "pumpkin_stem" => StemTint(state),
        "redstone_wire" => RedstoneTint(state),
        _ => 0xFFFFFF,
    };

    private static uint StemTint(BlockState s)
    {
        int age = s.Properties.TryGetValue("age", out var a) && int.TryParse(a, out var v) ? v : 0;
        return (uint)(age * 32) << 16 | (uint)(255 - age * 8) << 8 | (uint)(age * 4);
    }

    private static uint RedstoneTint(BlockState s)
    {
        int power = s.Properties.TryGetValue("power", out var p) && int.TryParse(p, out var v) ? v : 0;
        float f = power / 15f;
        float r = power == 0 ? 0.3f : f * 0.6f + 0.4f;
        float g = Math.Clamp(f * f * 0.7f - 0.5f, 0, 1), b = Math.Clamp(f * f * 0.6f - 0.7f, 0, 1);
        return (uint)(r * 255) << 16 | (uint)(g * 255) << 8 | (uint)(b * 255);
    }

    private static string StripNamespace(string id) => id.Contains(':') ? id[(id.IndexOf(':') + 1)..] : id;
}
