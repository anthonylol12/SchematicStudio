using SchematicStudio.BlockModels;
using SchematicStudio.Core.Model;
using SchematicStudio.Renderer3D.Appearance;

namespace SchematicStudio.Renderer3D.Meshing;

/// <summary>
/// Vértice de 28 bytes: posición (3 floats), color RGBA de 8 bits por canal (tinte × sombreado) y textura:
/// coordenadas dentro de la tesela (se repiten en las caras unidas) y número de tesela del atlas (−1 = solo color).
/// </summary>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 1)]
public readonly record struct MeshVertex(float X, float Y, float Z, uint Rgba, float U = 0, float V = 0, float Tile = -1)
{
    public const int SizeInBytes = 28;

    public static uint Pack(float r, float g, float b) =>
        (uint)(Math.Clamp(r, 0, 1) * 255) | ((uint)(Math.Clamp(g, 0, 1) * 255) << 8) | ((uint)(Math.Clamp(b, 0, 1) * 255) << 16) | 0xFF000000u;
}

/// <summary>
/// Malla de una sección de 32×32×32 bloques. Los índices de las caras translúcidas (agua, cristal de colores, hielo)
/// van al final, a partir de <see cref="TranslucentStart"/>, para dibujarlas después con mezcla de transparencia.
/// </summary>
public sealed class SectionMesh(Int3 section, MeshVertex[] vertices, uint[] indices, int translucentStart = -1)
{
    public Int3 Section { get; } = section;
    public MeshVertex[] Vertices { get; } = vertices;
    public uint[] Indices { get; } = indices;
    public int TranslucentStart { get; } = translucentStart < 0 ? indices.Length : translucentStart;
    public int FaceCount => Indices.Length / 6;
    public bool IsEmpty => Indices.Length == 0;
}

/// <summary>
/// Genera mallas por secciones con eliminación de caras ocultas. Solo se emiten las caras que limitan con aire o con
/// bloques que no ocultan. Con modelos del juego (<see cref="BakedModel"/>) se dibujan las formas reales con textura;
/// sin ellos (o en el modo comparación), cajas de color.
/// </summary>
public static class SectionMeshBuilder
{
    /// <summary>Lado de una sección de dibujo (2×2×2 chunks de almacenamiento): menos llamadas de dibujo en construcciones grandes.</summary>
    public const int SectionSize = 32;
    private const int ChunksPerSection = SectionSize / BlockStorage.ChunkSize;

    private static readonly (int dx, int dy, int dz)[] Normals = Faces.Normals;

    // Sombreado fijo por orientación (iluminación direccional simple): oeste, este, abajo, arriba, norte, sur.
    private static readonly float[] Shade = [0.70f, 0.70f, 0.50f, 1.00f, 0.85f, 0.85f];

    /// <summary>Apariencia por índice de paleta, con los índices ocultos marcados como invisibles.</summary>
    /// <param name="colorOverride">Color RGB (0xRRGGBB) forzado por índice de paleta, p. ej. en el modo comparación; 0 = sin forzar.</param>
    public static BlockAppearance[] ResolvePalette(Schematic schematic, IReadOnlySet<int>? hidden = null, IReadOnlyList<uint>? colorOverride = null)
    {
        var result = new BlockAppearance[schematic.Palette.Count];
        for (int i = 0; i < result.Length; i++)
        {
            if (hidden is not null && hidden.Contains(i))
            {
                result[i] = new BlockAppearance(RenderKind.Invisible, RenderShape.Full, 0, 0, 0);
                continue;
            }
            var a = BlockAppearanceProvider.Get(schematic.Palette[i]);
            if (colorOverride is not null && i < colorOverride.Count && colorOverride[i] != 0 && a.Kind != RenderKind.Invisible)
            {
                uint c = colorOverride[i];
                a = a with { R = ((c >> 16) & 0xFF) / 255f, G = ((c >> 8) & 0xFF) / 255f, B = (c & 0xFF) / 255f };
            }
            result[i] = a;
        }
        return result;
    }

    /// <summary>Modelos con textura por índice de paleta (null = caja de color).</summary>
    public static BakedModel?[] ResolveModels(Schematic schematic, BlockModelLibrary library)
    {
        var result = new BakedModel?[schematic.Palette.Count];
        for (int i = 0; i < result.Length; i++) result[i] = library.Get(schematic.Palette[i]);
        return result;
    }

    /// <summary>
    /// Modelos por posición para los bloques cuyo aspecto depende de su entidad de bloque (dibujos de estandartes,
    /// fragmentos de vasijas), por índice lineal. Solo se incluyen los que difieren del modelo del estado.
    /// </summary>
    public static Dictionary<int, BakedModel> ResolvePositionModels(Schematic schematic, BakedModel?[] models, BlockModelLibrary library)
    {
        var result = new Dictionary<int, BakedModel>();
        foreach (var be in schematic.BlockEntities)
        {
            var p = be.Position;
            if (!schematic.Contains(p.X, p.Y, p.Z)) continue;
            int index = schematic.GetPaletteIndex(p.X, p.Y, p.Z);
            var state = schematic.Palette[index];
            if (!state.Path.EndsWith("_banner", StringComparison.Ordinal) && state.Path != "decorated_pot") continue;
            if (library.GetWithData(state, be.Data) is { } m && !ReferenceEquals(m, models[index])) result[schematic.IndexOf(p.X, p.Y, p.Z)] = m;
        }
        return result;
    }

    /// <summary>
    /// Secciones que pueden contener algo visible. Si se pasa la apariencia, se omiten las secciones
    /// cuyos chunks están todos sin asignar y el valor por defecto es invisible (aire).
    /// </summary>
    public static IEnumerable<Int3> EnumerateSections(Schematic s, BlockAppearance[]? palette = null)
    {
        int nx = (s.Width + SectionSize - 1) / SectionSize;
        int ny = (s.Height + SectionSize - 1) / SectionSize;
        int nz = (s.Length + SectionSize - 1) / SectionSize;
        bool canSkip = palette is not null && palette[s.Blocks.DefaultIndex].Kind == RenderKind.Invisible;
        for (int y = 0; y < ny; y++)
        for (int z = 0; z < nz; z++)
        for (int x = 0; x < nx; x++)
        {
            var section = new Int3(x, y, z);
            if (canSkip && IsSectionEmpty(s, section)) continue;
            yield return section;
        }
    }

    private static bool IsSectionEmpty(Schematic s, Int3 section)
    {
        for (int dy = 0; dy < ChunksPerSection; dy++)
        for (int dz = 0; dz < ChunksPerSection; dz++)
        for (int dx = 0; dx < ChunksPerSection; dx++)
        {
            if (!s.Blocks.IsChunkEmpty(section.X * ChunksPerSection + dx, section.Y * ChunksPerSection + dy, section.Z * ChunksPerSection + dz))
                return false;
        }
        return true;
    }

    private sealed class Buffers
    {
        public readonly List<MeshVertex> Vertices = new(1024);
        public readonly List<uint> Indices = new(2048);
        public readonly List<MeshVertex> TVertices = new(64);
        public readonly List<uint> TIndices = new(128);
    }

    /// <param name="hiddenPositions">Índices lineales de bloques ocultos por el usuario (no se dibujan ni ocultan caras vecinas).</param>
    /// <param name="models">Modelos con textura por índice de paleta; null = todo con cajas de color.</param>
    public static SectionMesh Build(Schematic s, BlockAppearance[] palette, Int3 section, IReadOnlySet<int>? hiddenPositions = null,
        bool? greedy = null, BakedModel?[]? models = null, IReadOnlyDictionary<int, BakedModel>? positionModels = null)
    {
        var buf = new Buffers();
        ulong[][]? masks = (greedy ?? GreedyMeshing) ? CreateMasks() : null;
        int x0 = section.X * SectionSize, y0 = section.Y * SectionSize, z0 = section.Z * SectionSize;
        int x1 = Math.Min(x0 + SectionSize, s.Width), y1 = Math.Min(y0 + SectionSize, s.Height), z1 = Math.Min(z0 + SectionSize, s.Length);
        var blocks = s.Blocks;
        bool defaultInvisible = palette[blocks.DefaultIndex].Kind == RenderKind.Invisible;
        int cs = BlockStorage.ChunkSize;

        bool Hidden(int x, int y, int z) => hiddenPositions is not null && hiddenPositions.Contains(s.IndexOf(x, y, z));
        bool Occludes(int np) => models?[np] is { } nm ? nm.Occludes : palette[np].OccludesNeighbours;

        for (int y = y0; y < y1; y++)
        for (int z = z0; z < z1; z++)
        for (int x = x0; x < x1; x++)
        {
            // Salta de golpe los chunks vacíos (todo aire).
            if (defaultInvisible && (x & (cs - 1)) == 0 && blocks.IsChunkEmpty(x / cs, y / cs, z / cs))
            {
                x += cs - 1;
                continue;
            }
            int p = blocks.Get(x, y, z);
            var app = palette[p];
            if (app.Kind == RenderKind.Invisible) continue;
            if (Hidden(x, y, z)) continue;

            BakedModel? positioned = null;
            if (positionModels is not null) positionModels.TryGetValue(s.IndexOf(x, y, z), out positioned);
            if ((positioned ?? models?[p]) is { } model)
            {
                foreach (var q in model.Quads)
                {
                    if (q.CullFace is { } cf)
                    {
                        var (dx, dy, dz) = Normals[(int)cf];
                        int nx = x + dx, ny = y + dy, nz = z + dz;
                        if (s.Contains(nx, ny, nz) && !Hidden(nx, ny, nz))
                        {
                            int np = blocks.Get(nx, ny, nz);
                            if (Occludes(np)) continue;
                            if (model.CullsSameBlock && models?[np] is { CullsSameBlock: true } other && other.BlockName == model.BlockName) continue;
                        }
                    }
                    float sh = q.Shade ? Shade[(int)q.Normal] : 1f;
                    uint color = MeshVertex.Pack(((q.Tint >> 16) & 0xFF) / 255f * sh, ((q.Tint >> 8) & 0xFF) / 255f * sh, (q.Tint & 0xFF) / 255f * sh);
                    if (q.Mergeable && masks is not null)
                    {
                        ulong key = (ulong)(uint)(q.Tile + 1) << 32 | color;
                        if (q.Kind == TextureKind.Translucent) key |= 1UL << 63;
                        masks[(int)q.Normal][MaskIndex((int)q.Normal, x - x0, y - y0, z - z0)] = key;
                        continue;
                    }
                    bool translucent = q.Kind == TextureKind.Translucent;
                    var v = translucent ? buf.TVertices : buf.Vertices;
                    var idx = translucent ? buf.TIndices : buf.Indices;
                    uint b = (uint)v.Count;
                    for (int i = 0; i < 4; i++)
                    {
                        var pos = q.Positions[i];
                        v.Add(new MeshVertex(x + pos.X, y + pos.Y, z + pos.Z, color, q.Uvs[i].X, q.Uvs[i].Y, q.Tile));
                    }
                    idx.Add(b); idx.Add(b + 1); idx.Add(b + 2);
                    idx.Add(b); idx.Add(b + 2); idx.Add(b + 3);
                }
                continue;
            }

            // Sin modelo: caja de color con la forma aproximada.
            var (bx0, by0, bz0, bx1, by1, bz1) = Box(app.Shape);
            bool full = app.Shape == RenderShape.Full;
            for (int f = 0; f < 6; f++)
            {
                if (full)
                {
                    var (dx, dy, dz) = Normals[f];
                    int nx = x + dx, ny = y + dy, nz = z + dz;
                    if (s.Contains(nx, ny, nz) && !Hidden(nx, ny, nz))
                    {
                        int np = blocks.Get(nx, ny, nz);
                        if (Occludes(np)) continue;
                        if (app.Kind == RenderKind.Transparent && np == p) continue;
                    }
                }
                float sh = Shade[f];
                uint color = MeshVertex.Pack(app.R * sh, app.G * sh, app.B * sh);
                if (full && masks is not null)
                {
                    // Se anota en la máscara de su plano; luego se unen las caras iguales en rectángulos.
                    masks[f][MaskIndex(f, x - x0, y - y0, z - z0)] = color;
                    continue;
                }
                EmitBox(buf.Vertices, buf.Indices, (Face)f, x + bx0, y + by0, z + bz0, x + bx1, y + by1, z + bz1, color, -1, 0, 0, 0);
            }
        }

        if (masks is not null)
        {
            MergeFaces(masks, buf, x0, y0, z0, x1 - x0, y1 - y0, z1 - z0);
            _threadMasks = masks;
        }

        int translucentStart = buf.Indices.Count;
        uint offset = (uint)buf.Vertices.Count;
        buf.Vertices.AddRange(buf.TVertices);
        foreach (var i in buf.TIndices) buf.Indices.Add(i + offset);
        return new SectionMesh(section, buf.Vertices.ToArray(), buf.Indices.ToArray(), translucentStart);
    }

    // Índice en la máscara de un plano: (capa, v, u) con X: (u = z, v = y), Y: (u = x, v = z), Z: (u = x, v = y).
    private static int MaskIndex(int face, int lx, int ly, int lz) => (face >> 1) switch
    {
        0 => (lx * SectionSize + ly) * SectionSize + lz,
        1 => (ly * SectionSize + lz) * SectionSize + lx,
        _ => (lz * SectionSize + ly) * SectionSize + lx,
    };

    /// <summary>
    /// Mallado voraz («greedy meshing»): en cada plano, las caras contiguas iguales (misma textura, tinte y orientación)
    /// se unen en un rectángulo. La textura se repite bloque a bloque, así que se ve exactamente igual con muchas menos caras.
    /// </summary>
    private static void MergeFaces(ulong[][] masks, Buffers buf, int x0, int y0, int z0, int sx, int sy, int sz)
    {
        const int S = SectionSize;
        for (int f = 0; f < 6; f++)
        {
            var mask = masks[f];
            int axis = f >> 1;
            var (slices, su, sv) = axis switch { 0 => (sx, sz, sy), 1 => (sy, sx, sz), _ => (sz, sx, sy) };
            for (int slice = 0; slice < slices; slice++)
            {
                int plane = slice * S * S;
                for (int v = 0; v < sv; v++)
                for (int u = 0; u < su; u++)
                {
                    ulong key = mask[plane + v * S + u];
                    if (key == 0) continue;
                    int w = 1;
                    while (u + w < su && mask[plane + v * S + u + w] == key) w++;
                    int h = 1;
                    while (v + h < sv)
                    {
                        int row = plane + (v + h) * S + u;
                        bool same = true;
                        for (int k = 0; k < w; k++) if (mask[row + k] != key) { same = false; break; }
                        if (!same) break;
                        h++;
                    }
                    for (int dv = 0; dv < h; dv++) Array.Clear(mask, plane + (v + dv) * S + u, w);

                    var (bx0, by0, bz0, bx1, by1, bz1) = axis switch
                    {
                        0 => (x0 + slice, y0 + v, z0 + u, x0 + slice + 1, y0 + v + h, z0 + u + w),
                        1 => (x0 + u, y0 + slice, z0 + v, x0 + u + w, y0 + slice + 1, z0 + v + h),
                        _ => (x0 + u, y0 + v, z0 + slice, x0 + u + w, y0 + v + h, z0 + slice + 1),
                    };
                    int tile = (int)((key >> 32) & 0x7FFFFFFF) - 1;
                    bool translucent = (key >> 63) != 0;
                    EmitBox(translucent ? buf.TVertices : buf.Vertices, translucent ? buf.TIndices : buf.Indices, (Face)f,
                        bx0, by0, bz0, bx1, by1, bz1, (uint)key, tile, x0, y0, z0);
                }
            }
        }
    }

    /// <summary>Unir caras iguales en rectángulos (activado por defecto; se puede desactivar para comparar).</summary>
    public static bool GreedyMeshing { get; set; } = Environment.GetEnvironmentVariable("SCHEMATICSTUDIO_GREEDY") != "0";

    [ThreadStatic] private static ulong[][]? _threadMasks;

    /// <summary>Máscaras reutilizadas por hilo: MergeFaces deja todas a cero al consumirlas.</summary>
    private static ulong[][] CreateMasks()
    {
        if (_threadMasks is { } cached) { _threadMasks = null; return cached; }
        var m = new ulong[6][];
        for (int i = 0; i < 6; i++) m[i] = new ulong[SectionSize * SectionSize * SectionSize];
        return m;
    }

    private static (float, float, float, float, float, float) Box(RenderShape shape) => shape switch
    {
        RenderShape.BottomSlab => (0, 0, 0, 1, 0.5f, 1),
        RenderShape.TopSlab => (0, 0.5f, 0, 1, 1, 1),
        RenderShape.Flat => (0, 0, 0, 1, 0.0625f, 1),
        RenderShape.Post => (0.375f, 0, 0.375f, 0.625f, 1, 0.625f),
        RenderShape.Wall => (0.25f, 0, 0.25f, 0.75f, 1, 0.75f),
        RenderShape.Small => (0.3f, 0, 0.3f, 0.7f, 0.6f, 0.7f),
        _ => (0, 0, 0, 1, 1, 1),
    };

    /// <summary>
    /// Cara de una caja. Con textura, las coordenadas salen de la posición (relativa a la sección) con la misma
    /// orientación que la cara de un cubo de Minecraft, así la textura se repite igual que en bloques sueltos.
    /// </summary>
    private static void EmitBox(List<MeshVertex> v, List<uint> idx, Face face,
        float x0, float y0, float z0, float x1, float y1, float z1, uint c, int tile, int ox, int oy, int oz)
    {
        uint baseIndex = (uint)v.Count;
        void V(float x, float y, float z)
        {
            if (tile < 0) { v.Add(new MeshVertex(x, y, z, c)); return; }
            float lx = x - ox, ly = y - oy, lz = z - oz;
            var (u, t) = face switch
            {
                Face.Up => (lx, lz),
                Face.Down => (lx, -lz),
                Face.North => (-lx, -ly),
                Face.South => (lx, -ly),
                Face.West => (lz, -ly),
                _ => (-lz, -ly),
            };
            v.Add(new MeshVertex(x, y, z, c, u, t, tile));
        }

        switch (face)
        {
            case Face.West: V(x0, y0, z0); V(x0, y0, z1); V(x0, y1, z1); V(x0, y1, z0); break;
            case Face.East: V(x1, y0, z1); V(x1, y0, z0); V(x1, y1, z0); V(x1, y1, z1); break;
            case Face.Down: V(x0, y0, z0); V(x1, y0, z0); V(x1, y0, z1); V(x0, y0, z1); break;
            case Face.Up: V(x0, y1, z1); V(x1, y1, z1); V(x1, y1, z0); V(x0, y1, z0); break;
            case Face.North: V(x1, y0, z0); V(x0, y0, z0); V(x0, y1, z0); V(x1, y1, z0); break;
            case Face.South: V(x0, y0, z1); V(x1, y0, z1); V(x1, y1, z1); V(x0, y1, z1); break;
        }
        idx.Add(baseIndex); idx.Add(baseIndex + 1); idx.Add(baseIndex + 2);
        idx.Add(baseIndex); idx.Add(baseIndex + 2); idx.Add(baseIndex + 3);
    }
}
