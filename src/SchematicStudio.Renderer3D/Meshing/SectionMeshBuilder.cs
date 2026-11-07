using SchematicStudio.Core.Model;
using SchematicStudio.Renderer3D.Appearance;

namespace SchematicStudio.Renderer3D.Meshing;

/// <summary>Vértice compacto de 16 bytes: posición (3 floats) + color RGBA de 8 bits por canal.</summary>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, Pack = 1)]
public readonly record struct MeshVertex(float X, float Y, float Z, uint Rgba)
{
    public const int SizeInBytes = 16;

    public static uint Pack(float r, float g, float b) =>
        (uint)(Math.Clamp(r, 0, 1) * 255) | ((uint)(Math.Clamp(g, 0, 1) * 255) << 8) | ((uint)(Math.Clamp(b, 0, 1) * 255) << 16) | 0xFF000000u;
}

/// <summary>Malla de una sección de 32×32×32 bloques.</summary>
public sealed class SectionMesh(Int3 section, MeshVertex[] vertices, uint[] indices)
{
    public Int3 Section { get; } = section;
    public MeshVertex[] Vertices { get; } = vertices;
    public uint[] Indices { get; } = indices;
    public int FaceCount => Indices.Length / 6;
    public bool IsEmpty => Indices.Length == 0;
}

/// <summary>
/// Genera mallas por secciones con eliminación de caras ocultas. Solo se emiten las caras que
/// limitan con aire o con bloques que no ocultan (translúcidos o de forma incompleta), lo que
/// reduce drásticamente el número de triángulos en construcciones macizas.
/// </summary>
public static class SectionMeshBuilder
{
    /// <summary>Lado de una sección de dibujo (2×2×2 chunks de almacenamiento): menos llamadas de dibujo en construcciones grandes.</summary>
    public const int SectionSize = 32;
    private const int ChunksPerSection = SectionSize / BlockStorage.ChunkSize;

    private enum Face { West, East, Down, Up, North, South }

    private static readonly (int dx, int dy, int dz)[] Normals =
    [
        (-1, 0, 0), (1, 0, 0), (0, -1, 0), (0, 1, 0), (0, 0, -1), (0, 0, 1),
    ];

    // Sombreado fijo por orientación (iluminación direccional simple).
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

    /// <param name="hiddenPositions">Índices lineales de bloques ocultos por el usuario (no se dibujan ni ocultan caras vecinas).</param>
    public static SectionMesh Build(Schematic s, BlockAppearance[] palette, Int3 section, IReadOnlySet<int>? hiddenPositions = null, bool? greedy = null)
    {
        var vertices = new List<MeshVertex>(1024);
        var indices = new List<uint>(2048);
        uint[][]? masks = (greedy ?? GreedyMeshing) ? CreateMasks() : null;
        int x0 = section.X * SectionSize, y0 = section.Y * SectionSize, z0 = section.Z * SectionSize;
        int x1 = Math.Min(x0 + SectionSize, s.Width), y1 = Math.Min(y0 + SectionSize, s.Height), z1 = Math.Min(z0 + SectionSize, s.Length);
        var blocks = s.Blocks;
        bool defaultInvisible = palette[blocks.DefaultIndex].Kind == RenderKind.Invisible;
        int cs = BlockStorage.ChunkSize;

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
            if (hiddenPositions is not null && hiddenPositions.Contains(s.IndexOf(x, y, z))) continue;

            var (bx0, by0, bz0, bx1, by1, bz1) = Box(app.Shape);
            bool full = app.Shape == RenderShape.Full;
            bool mergeable = full && masks is not null;

            for (int f = 0; f < 6; f++)
            {
                if (full)
                {
                    var (dx, dy, dz) = Normals[f];
                    int nx = x + dx, ny = y + dy, nz = z + dz;
                    if (s.Contains(nx, ny, nz))
                    {
                        int np = blocks.Get(nx, ny, nz);
                        var nApp = palette[np];
                        bool neighbourHidden = hiddenPositions is not null && hiddenPositions.Contains(s.IndexOf(nx, ny, nz));
                        if (nApp.OccludesNeighbours && !neighbourHidden) continue;
                        if (app.Kind == RenderKind.Transparent && np == p) continue;
                    }
                }
                if (mergeable)
                {
                    // Se anota en la máscara de su plano; luego se unen las caras iguales en rectángulos.
                    float sh = Shade[f];
                    uint key = MeshVertex.Pack(app.R * sh, app.G * sh, app.B * sh);
                    int lx = x - x0, ly = y - y0, lz = z - z0;
                    int idx = (f >> 1) switch
                    {
                        0 => (lx * SectionSize + ly) * SectionSize + lz, // X: plano (u = z, v = y)
                        1 => (ly * SectionSize + lz) * SectionSize + lx, // Y: plano (u = x, v = z)
                        _ => (lz * SectionSize + ly) * SectionSize + lx, // Z: plano (u = x, v = y)
                    };
                    masks![f][idx] = key;
                    continue;
                }
                EmitFace(vertices, indices, (Face)f, x + bx0, y + by0, z + bz0, x + bx1, y + by1, z + bz1, app);
            }
        }

        if (masks is not null)
        {
            MergeFaces(masks, vertices, indices, x0, y0, z0, x1 - x0, y1 - y0, z1 - z0);
            _threadMasks = masks;
        }
        return new SectionMesh(section, vertices.ToArray(), indices.ToArray());
    }

    /// <summary>
    /// Mallado voraz («greedy meshing»): en cada plano, las caras contiguas del mismo color y orientación se unen en
    /// un solo rectángulo. Como el visor colorea por bloque (sin texturas), el resultado se ve igual con muchas menos caras.
    /// </summary>
    private static void MergeFaces(uint[][] masks, List<MeshVertex> vertices, List<uint> indices, int x0, int y0, int z0, int sx, int sy, int sz)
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
                    uint key = mask[plane + v * S + u];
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
                    EmitFace(vertices, indices, (Face)f, bx0, by0, bz0, bx1, by1, bz1, key);
                }
            }
        }
    }

    /// <summary>Unir caras iguales en rectángulos (activado por defecto; se puede desactivar para comparar).</summary>
    public static bool GreedyMeshing { get; set; } = Environment.GetEnvironmentVariable("SCHEMATICSTUDIO_GREEDY") != "0";

    [ThreadStatic] private static uint[][]? _threadMasks;

    /// <summary>Máscaras reutilizadas por hilo: MergeFaces deja todas a cero al consumirlas.</summary>
    private static uint[][] CreateMasks()
    {
        if (_threadMasks is { } cached) { _threadMasks = null; return cached; }
        var m = new uint[6][];
        for (int i = 0; i < 6; i++) m[i] = new uint[SectionSize * SectionSize * SectionSize];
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

    private static void EmitFace(List<MeshVertex> v, List<uint> idx, Face face,
        float x0, float y0, float z0, float x1, float y1, float z1, BlockAppearance app)
    {
        float s = Shade[(int)face];
        EmitFace(v, idx, face, x0, y0, z0, x1, y1, z1, MeshVertex.Pack(app.R * s, app.G * s, app.B * s));
    }

    private static void EmitFace(List<MeshVertex> v, List<uint> idx, Face face,
        float x0, float y0, float z0, float x1, float y1, float z1, uint c)
    {
        uint baseIndex = (uint)v.Count;

        switch (face)
        {
            case Face.West:
                V(v, x0, y0, z0, c); V(v, x0, y0, z1, c); V(v, x0, y1, z1, c); V(v, x0, y1, z0, c); break;
            case Face.East:
                V(v, x1, y0, z1, c); V(v, x1, y0, z0, c); V(v, x1, y1, z0, c); V(v, x1, y1, z1, c); break;
            case Face.Down:
                V(v, x0, y0, z0, c); V(v, x1, y0, z0, c); V(v, x1, y0, z1, c); V(v, x0, y0, z1, c); break;
            case Face.Up:
                V(v, x0, y1, z1, c); V(v, x1, y1, z1, c); V(v, x1, y1, z0, c); V(v, x0, y1, z0, c); break;
            case Face.North:
                V(v, x1, y0, z0, c); V(v, x0, y0, z0, c); V(v, x0, y1, z0, c); V(v, x1, y1, z0, c); break;
            case Face.South:
                V(v, x0, y0, z1, c); V(v, x1, y0, z1, c); V(v, x1, y1, z1, c); V(v, x0, y1, z1, c); break;
        }

        idx.Add(baseIndex); idx.Add(baseIndex + 1); idx.Add(baseIndex + 2);
        idx.Add(baseIndex); idx.Add(baseIndex + 2); idx.Add(baseIndex + 3);
    }

    private static void V(List<MeshVertex> v, float x, float y, float z, uint c) => v.Add(new MeshVertex(x, y, z, c));
}
