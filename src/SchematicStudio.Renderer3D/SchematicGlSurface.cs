using System.Collections.Concurrent;
using System.Numerics;
using Avalonia;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using SchematicStudio.Core.Model;
using SchematicStudio.Renderer3D.Camera;
using SchematicStudio.Renderer3D.Meshing;
using Silk.NET.OpenGL;

namespace SchematicStudio.Renderer3D;

/// <summary>
/// Superficie OpenGL. Recibe mallas ya generadas en segundo plano y las sube a la GPU en el hilo
/// de render; dibuja además la cuadrícula, los ejes, el contorno y los bloques resaltados.
/// Funciona tanto con OpenGL de escritorio (3.3) como con OpenGL ES 3.0 (ANGLE, predeterminado
/// de Avalonia en Windows).
/// </summary>
internal sealed unsafe class SchematicGlSurface : OpenGlControlBase
{
    private sealed class GpuMesh
    {
        public uint Vao, Vbo, Ebo;
        public int IndexCount;
        public int TranslucentStart;
        public Vector3 Center;
        // Caras translúcidas: índices y centros (para ordenarlas de lejos a cerca cuando se mueve la cámara).
        public uint[]? TranslucentIndices;
        public Vector3[]? QuadCenters;
        public Vector3 SortedFrom = new(float.NaN);
    }

    private readonly ConcurrentQueue<(int Generation, SectionMesh Mesh)> _pendingUploads = new();
    private readonly Dictionary<Int3, GpuMesh> _meshes = new();
    private GL? _gl;
    private uint _program;
    private int _mvpLocation;
    private int _atlasLocation;
    private uint _atlasTexture;
    private byte[]? _atlasUploaded;
    private uint _lineVao, _lineVbo;
    private int _uploadedGeneration;
    private volatile int _generation;
    private string? _initError;

    public OrbitCamera Camera { get; } = new();
    public bool ShowGrid { get; set; } = true;
    public bool ShowAxes { get; set; } = true;
    public bool ShowBounds { get; set; } = true;
    public Int3? ModelSize { get; set; }
    /// <summary>Atlas de texturas RGBA (1024×1024) de los modelos del juego; null = sin texturas.</summary>
    public byte[]? AtlasPixels { get; set; }
    /// <summary>Versión del atlas: si cambia (se han añadido teselas), se vuelve a subir.</summary>
    public int AtlasVersion { get; set; }
    private int _uploadedVersion = -1;
    /// <summary>Origen (punto de pegado) en coordenadas del modelo; los ejes parten de él.</summary>
    public Int3 OriginPoint { get; set; }
    public Int3? Selected { get; set; }
    public Int3? Hovered { get; set; }
    public IReadOnlyCollection<Int3> Highlighted { get; set; } = Array.Empty<Int3>();
    public string? RendererInfo { get; private set; }
    public event Action<string>? DiagnosticMessage;

    /// <summary>Invalida todas las mallas actuales; las de generaciones anteriores se descartan.</summary>
    public int BeginNewGeneration() => Interlocked.Increment(ref _generation);

    /// <summary>
    /// Encola una malla para subirla a la GPU. Puede llamarse desde cualquier hilo; la petición de
    /// fotograma la hace el visor desde el hilo de la interfaz (ver <see cref="HasPendingUploads"/>).
    /// </summary>
    public void EnqueueMesh(int generation, SectionMesh mesh) => _pendingUploads.Enqueue((generation, mesh));

    public bool HasPendingUploads => !_pendingUploads.IsEmpty;

    /// <summary>Generación actual de mallas (para actualizaciones parciales sin invalidar el resto).</summary>
    public int Generation => _generation;

    /// <summary>Región en curso de selección (dos esquinas), dibujada en naranja.</summary>
    public (Int3 Min, Int3 Max)? RegionBox { get; set; }

    /// <summary>Número de secciones ya en la GPU (diagnóstico).</summary>
    public int UploadedSections => _meshes.Count;

    protected override void OnOpenGlInit(GlInterface gl)
    {
        try
        {
            _gl = GL.GetApi(gl.GetProcAddress);
            var version = _gl.GetStringS(StringName.Version) ?? "";
            var renderer = _gl.GetStringS(StringName.Renderer) ?? "";
            bool es = version.Contains("OpenGL ES", StringComparison.OrdinalIgnoreCase);
            RendererInfo = $"{renderer} — {version}";
            DiagnosticMessage?.Invoke($"OpenGL inicializado: {RendererInfo}");

            string header = es ? "#version 300 es\nprecision highp float;\n" : "#version 330 core\n";
            _program = CreateProgram(header + VertexSource, header + FragmentSource);
            _mvpLocation = _gl.GetUniformLocation(_program, "uMvp");
            _atlasLocation = _gl.GetUniformLocation(_program, "uAtlas");

            _lineVao = _gl.GenVertexArray();
            _lineVbo = _gl.GenBuffer();
            _gl.BindVertexArray(_lineVao);
            _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _lineVbo);
            ConfigureAttributes();
            _gl.BindVertexArray(0);
        }
        catch (Exception ex)
        {
            _initError = ex.Message;
            DiagnosticMessage?.Invoke($"Error al inicializar OpenGL: {ex.Message}");
        }
    }

    protected override void OnOpenGlDeinit(GlInterface gl)
    {
        if (_gl is null) return;
        foreach (var m in _meshes.Values) DeleteMesh(m);
        _meshes.Clear();
        _gl.DeleteBuffer(_lineVbo);
        if (_atlasTexture != 0) _gl.DeleteTexture(_atlasTexture);
        _gl.DeleteVertexArray(_lineVao);
        _gl.DeleteProgram(_program);
        _gl = null;
    }

    protected override void OnOpenGlRender(GlInterface gl, int fb)
    {
        if (_gl is null || _initError is not null) return;
        var g = _gl;

        double scaling = VisualRoot?.RenderScaling ?? 1.0;
        int w = Math.Max(1, (int)(Bounds.Width * scaling));
        int h = Math.Max(1, (int)(Bounds.Height * scaling));

        g.BindFramebuffer(FramebufferTarget.Framebuffer, (uint)fb);
        g.Viewport(0, 0, (uint)w, (uint)h);
        g.ClearColor(0.118f, 0.122f, 0.137f, 1f);
        g.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
        g.Enable(EnableCap.DepthTest);
        g.DepthFunc(DepthFunction.Lequal);
        g.Disable(EnableCap.CullFace);

        ProcessUploads();

        var mvp = Camera.View * Camera.Projection((float)w / h);
        g.UseProgram(_program);
        g.UniformMatrix4(_mvpLocation, 1, false, (float*)&mvp);
        UploadAtlas();
        g.ActiveTexture(TextureUnit.Texture0);
        g.BindTexture(TextureTarget.Texture2D, _atlasTexture);
        g.Uniform1(_atlasLocation, 0);

        // 1) Opaco y recortado (hojas, plantas, cristal): con profundidad.
        foreach (var mesh in _meshes.Values)
        {
            if (mesh.TranslucentStart == 0) continue;
            g.BindVertexArray(mesh.Vao);
            g.DrawElements(PrimitiveType.Triangles, (uint)mesh.TranslucentStart, DrawElementsType.UnsignedInt, (void*)0);
        }
        // 2) Translúcido (agua, cristal tintado, hielo): mezcla de transparencia sin escribir profundidad.
        g.Enable(EnableCap.Blend);
        g.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
        g.DepthMask(false);
        var eye = Camera.Position;
        foreach (var mesh in _meshes.Values.Where(m => m.IndexCount > m.TranslucentStart).OrderByDescending(m => Vector3.DistanceSquared(m.Center, eye)))
        {
            int count = mesh.IndexCount - mesh.TranslucentStart;
            g.BindVertexArray(mesh.Vao);
            SortTranslucent(mesh, eye);
            g.DrawElements(PrimitiveType.Triangles, (uint)count, DrawElementsType.UnsignedInt, (void*)(mesh.TranslucentStart * sizeof(uint)));
        }
        g.DepthMask(true);
        g.Disable(EnableCap.Blend);

        DrawLines();

        g.BindVertexArray(0);
        g.UseProgram(0);
        g.Disable(EnableCap.DepthTest);
    }

    private void ProcessUploads()
    {
        var g = _gl!;
        int generation = _generation;
        if (generation != _uploadedGeneration)
        {
            foreach (var m in _meshes.Values) DeleteMesh(m);
            _meshes.Clear();
            _uploadedGeneration = generation;
        }

        // Limita el tiempo de subida por fotograma (~12 ms) para no bloquear la interfaz (carga progresiva).
        long deadline = System.Diagnostics.Stopwatch.GetTimestamp() + System.Diagnostics.Stopwatch.Frequency * 12 / 1000;
        while (System.Diagnostics.Stopwatch.GetTimestamp() < deadline && _pendingUploads.TryDequeue(out var item))
        {
            if (item.Generation != generation) continue;
            if (_meshes.Remove(item.Mesh.Section, out var old)) DeleteMesh(old);
            if (item.Mesh.IsEmpty) continue;

            var gpu = new GpuMesh { Vao = g.GenVertexArray(), Vbo = g.GenBuffer(), Ebo = g.GenBuffer(), IndexCount = item.Mesh.Indices.Length, TranslucentStart = item.Mesh.TranslucentStart };
            g.BindVertexArray(gpu.Vao);
            g.BindBuffer(BufferTargetARB.ArrayBuffer, gpu.Vbo);
            g.BufferData<MeshVertex>(BufferTargetARB.ArrayBuffer, item.Mesh.Vertices, BufferUsageARB.StaticDraw);
            g.BindBuffer(BufferTargetARB.ElementArrayBuffer, gpu.Ebo);
            g.BufferData<uint>(BufferTargetARB.ElementArrayBuffer, item.Mesh.Indices, BufferUsageARB.StaticDraw);
            ConfigureAttributes();
            g.BindVertexArray(0);
            gpu.Center = new Vector3(item.Mesh.Section.X, item.Mesh.Section.Y, item.Mesh.Section.Z) * SectionMeshBuilder.SectionSize + new Vector3(SectionMeshBuilder.SectionSize / 2f);
            int tCount = item.Mesh.Indices.Length - item.Mesh.TranslucentStart;
            if (tCount > 0)
            {
                gpu.TranslucentIndices = item.Mesh.Indices[item.Mesh.TranslucentStart..];
                gpu.QuadCenters = new Vector3[tCount / 6];
                for (int q = 0; q < gpu.QuadCenters.Length; q++)
                {
                    var c = Vector3.Zero;
                    foreach (int k in new[] { 0, 1, 2, 5 })
                    {
                        var v = item.Mesh.Vertices[gpu.TranslucentIndices[q * 6 + k]];
                        c += new Vector3(v.X, v.Y, v.Z);
                    }
                    gpu.QuadCenters[q] = c / 4;
                }
            }
            _meshes[item.Mesh.Section] = gpu;
        }
    }

    private void ConfigureAttributes()
    {
        var g = _gl!;
        const uint stride = MeshVertex.SizeInBytes;
        g.EnableVertexAttribArray(0);
        g.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, stride, (void*)0);
        g.EnableVertexAttribArray(1);
        g.VertexAttribPointer(1, 4, VertexAttribPointerType.UnsignedByte, true, stride, (void*)12);
        g.EnableVertexAttribArray(2);
        g.VertexAttribPointer(2, 3, VertexAttribPointerType.Float, false, stride, (void*)16);
    }

    /// <summary>
    /// Ordena las caras translúcidas de una sección de la más lejana a la más cercana (como hace Minecraft), para que el agua
    /// y el cristal tintado se mezclen en el orden correcto. Solo se reordena cuando la cámara se ha movido medio bloque.
    /// </summary>
    private void SortTranslucent(GpuMesh mesh, Vector3 eye)
    {
        if (mesh.QuadCenters is not { } centers || mesh.TranslucentIndices is not { } source) return;
        if (Vector3.DistanceSquared(mesh.SortedFrom, eye) < 0.25f) return;
        mesh.SortedFrom = eye;
        var order = new int[centers.Length];
        var keys = new float[centers.Length];
        for (int i = 0; i < order.Length; i++) { order[i] = i; keys[i] = -Vector3.DistanceSquared(centers[i], eye); }
        Array.Sort(keys, order);
        var sorted = new uint[source.Length];
        for (int i = 0; i < order.Length; i++) Array.Copy(source, order[i] * 6, sorted, i * 6, 6);
        var g = _gl!;
        g.BindBuffer(BufferTargetARB.ElementArrayBuffer, mesh.Ebo);
        fixed (uint* p = sorted)
            g.BufferSubData(BufferTargetARB.ElementArrayBuffer, (nint)(mesh.TranslucentStart * sizeof(uint)), (nuint)(sorted.Length * sizeof(uint)), p);
    }

    /// <summary>Sube el atlas a la GPU cuando cambia (texturas de 16×16 sin suavizado, como en el juego).</summary>
    private void UploadAtlas()
    {
        var g = _gl!;
        var pixels = AtlasPixels;
        if (_atlasTexture == 0)
        {
            _atlasTexture = g.GenTexture();
            g.BindTexture(TextureTarget.Texture2D, _atlasTexture);
            byte[] white = [255, 255, 255, 255];
            fixed (byte* p = white)
                g.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, 1, 1, 0, PixelFormat.Rgba, PixelType.UnsignedByte, p);
            SetNearest();
        }
        int version = AtlasVersion;
        if (pixels is null || (ReferenceEquals(pixels, _atlasUploaded) && version == _uploadedVersion)) return;
        g.BindTexture(TextureTarget.Texture2D, _atlasTexture);
        uint size = (uint)Math.Sqrt(pixels.Length / 4);
        fixed (byte* p = pixels)
            g.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, size, size, 0, PixelFormat.Rgba, PixelType.UnsignedByte, p);
        SetNearest();
        _atlasUploaded = pixels;
        _uploadedVersion = version;

        void SetNearest()
        {
            g.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
            g.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
            g.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
            g.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        }
    }

    private void DrawLines()
    {
        var g = _gl!;
        var lines = new List<MeshVertex>(1024);
        var size = ModelSize;

        if (ShowGrid && size is { } s)
        {
            int pad = 4;
            int step = Math.Max(s.X, s.Z) > 256 ? 16 : 1;
            var minor = new Vector3(0.24f, 0.25f, 0.28f);
            var major = new Vector3(0.33f, 0.34f, 0.38f);
            for (int x = -pad; x <= s.X + pad; x += step)
                Line(lines, new(x, 0, -pad), new(x, 0, s.Z + pad), x % 16 == 0 ? major : minor);
            for (int z = -pad; z <= s.Z + pad; z += step)
                Line(lines, new(-pad, 0, z), new(s.X + pad, 0, z), z % 16 == 0 ? major : minor);
        }

        if (ShowAxes)
        {
            float len = size is { } sz ? Math.Max(5, Math.Max(sz.X, Math.Max(sz.Y, sz.Z)) * 0.3f) : 10;
            var o = new Vector3(OriginPoint.X, OriginPoint.Y + 0.01f, OriginPoint.Z);
            Line(lines, o, o + new Vector3(len, 0, 0), new(0.93f, 0.27f, 0.27f));
            Line(lines, o, o + new Vector3(0, len, 0), new(0.40f, 0.82f, 0.33f));
            Line(lines, o, o + new Vector3(0, 0, len), new(0.30f, 0.55f, 0.98f));
            // Bloque de origen (punto de pegado) en magenta.
            var ob = new Vector3(OriginPoint.X, OriginPoint.Y, OriginPoint.Z);
            Box(lines, ob, ob + Vector3.One, new Vector3(0.95f, 0.35f, 0.85f), 0.04f);
        }

        if (ShowBounds && size is { } b)
            Box(lines, Vector3.Zero, new Vector3(b.X, b.Y, b.Z), new Vector3(0.55f, 0.57f, 0.62f), 0);

        foreach (var hl in Highlighted.Take(20000))
            Box(lines, new(hl.X, hl.Y, hl.Z), new(hl.X + 1, hl.Y + 1, hl.Z + 1), new Vector3(1f, 0.78f, 0.2f), 0.01f);
        if (RegionBox is { } rb)
            Box(lines, new(rb.Min.X, rb.Min.Y, rb.Min.Z), new(rb.Max.X + 1, rb.Max.Y + 1, rb.Max.Z + 1), new Vector3(1f, 0.55f, 0.1f), 0.03f);
        if (Hovered is { } hv)
            Box(lines, new(hv.X, hv.Y, hv.Z), new(hv.X + 1, hv.Y + 1, hv.Z + 1), new Vector3(0.95f, 0.95f, 0.95f), 0.005f);
        if (Selected is { } sel)
            Box(lines, new(sel.X, sel.Y, sel.Z), new(sel.X + 1, sel.Y + 1, sel.Z + 1), new Vector3(0.24f, 0.56f, 1f), 0.02f);

        if (lines.Count == 0) return;
        g.BindVertexArray(_lineVao);
        g.BindBuffer(BufferTargetARB.ArrayBuffer, _lineVbo);
        g.BufferData<MeshVertex>(BufferTargetARB.ArrayBuffer, lines.ToArray(), BufferUsageARB.DynamicDraw);
        g.DrawArrays(PrimitiveType.Lines, 0, (uint)lines.Count);
    }

    private static void Line(List<MeshVertex> l, Vector3 a, Vector3 b, Vector3 c)
    {
        uint rgba = MeshVertex.Pack(c.X, c.Y, c.Z);
        l.Add(new MeshVertex(a.X, a.Y, a.Z, rgba));
        l.Add(new MeshVertex(b.X, b.Y, b.Z, rgba));
    }

    private static void Box(List<MeshVertex> l, Vector3 min, Vector3 max, Vector3 c, float grow)
    {
        min -= new Vector3(grow);
        max += new Vector3(grow);
        Vector3 P(int i) => new((i & 1) != 0 ? max.X : min.X, (i & 2) != 0 ? max.Y : min.Y, (i & 4) != 0 ? max.Z : min.Z);
        int[] edges = [0, 1, 2, 3, 4, 5, 6, 7, 0, 2, 1, 3, 4, 6, 5, 7, 0, 4, 1, 5, 2, 6, 3, 7];
        for (int i = 0; i < edges.Length; i += 2) Line(l, P(edges[i]), P(edges[i + 1]), c);
    }

    private void DeleteMesh(GpuMesh m)
    {
        _gl!.DeleteBuffer(m.Vbo);
        _gl.DeleteBuffer(m.Ebo);
        _gl.DeleteVertexArray(m.Vao);
    }

    private uint CreateProgram(string vs, string fs)
    {
        var g = _gl!;
        uint v = Compile(ShaderType.VertexShader, vs);
        uint f = Compile(ShaderType.FragmentShader, fs);
        uint p = g.CreateProgram();
        g.AttachShader(p, v);
        g.AttachShader(p, f);
        g.BindAttribLocation(p, 0, "aPos");
        g.BindAttribLocation(p, 1, "aColor");
        g.BindAttribLocation(p, 2, "aTex");
        g.LinkProgram(p);
        g.GetProgram(p, ProgramPropertyARB.LinkStatus, out int ok);
        if (ok == 0) throw new InvalidOperationException("Error al enlazar shaders: " + g.GetProgramInfoLog(p));
        g.DeleteShader(v);
        g.DeleteShader(f);
        return p;
    }

    private uint Compile(ShaderType type, string source)
    {
        var g = _gl!;
        uint s = g.CreateShader(type);
        g.ShaderSource(s, source);
        g.CompileShader(s);
        g.GetShader(s, ShaderParameterName.CompileStatus, out int ok);
        if (ok == 0) throw new InvalidOperationException($"Error al compilar {type}: " + g.GetShaderInfoLog(s));
        return s;
    }

    private const string VertexSource = """
        in vec3 aPos;
        in vec4 aColor;
        in vec3 aTex;
        uniform mat4 uMvp;
        out vec4 vColor;
        out vec3 vTex;
        void main() {
            vColor = aColor;
            vTex = aTex;
            gl_Position = uMvp * vec4(aPos, 1.0);
        }
        """;

    // Tesela −1: solo color. Si no, se toma la textura de su tesela del atlas (64×64 teselas) repitiéndola
    // bloque a bloque (fract) para que las caras unidas por el mallado voraz se vean igual que sueltas.
    private const string FragmentSource = """
        in vec4 vColor;
        in vec3 vTex;
        uniform sampler2D uAtlas;
        out vec4 fragColor;
        void main() {
            if (vTex.z < -0.5) { fragColor = vec4(vColor.rgb, 1.0); return; }
            float tile = floor(vTex.z + 0.5);
            vec2 cell = vec2(mod(tile, 64.0), floor(tile / 64.0));
            vec2 f = clamp(fract(vTex.xy), 0.0005, 0.9995);
            vec4 c = texture(uAtlas, (cell + f) / 64.0) * vColor;
            if (c.a < 0.1) discard;
            fragColor = c;
        }
        """;
}
