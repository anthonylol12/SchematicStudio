using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SchematicStudio.Core.Model;
using SchematicStudio.Renderer3D.Appearance;
using SchematicStudio.Renderer3D.Camera;
using SchematicStudio.Renderer3D.Meshing;
using SchematicStudio.Renderer3D.Picking;

namespace SchematicStudio.Renderer3D;

/// <summary>
/// Visor 3D interactivo de una construcción.
/// Ratón: botón izquierdo = orbitar · derecho/central o Mayús+izquierdo = desplazar · rueda = zoom ·
/// clic = seleccionar bloque. Teclado: F = encuadrar, 1/3/7 = frontal/lateral/superior,
/// 5 = isométrica, Esc = quitar selección.
/// </summary>
public sealed class SchematicViewport : Panel
{
    private readonly SchematicGlSurface _surface = new();
    private readonly TextBlock _overlayInfo;
    private readonly TextBlock _overlayAxes;
    private Schematic? _schematic;
    private BlockAppearance[] _appearance = [];
    private BlockModels.BakedModel?[]? _models;
    private HashSet<int> _hidden = new();
    private CancellationTokenSource? _meshCts;

    private Point _pressPoint;
    private Point _lastPoint;
    private bool _dragging;
    private bool _panning;
    private bool _moved;

    public SchematicViewport()
    {
        Background = Brushes.Transparent;
        Focusable = true;
        ClipToBounds = true;
        Children.Add(_surface);

        _overlayInfo = new TextBlock
        {
            Margin = new Thickness(10, 8),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Foreground = new SolidColorBrush(Color.FromRgb(0xC8, 0xCC, 0xD4)),
            FontSize = 12,
            IsHitTestVisible = false,
        };
        _overlayAxes = new TextBlock
        {
            Margin = new Thickness(10, 8),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            FontSize = 11,
            IsHitTestVisible = false,
            Inlines = new Avalonia.Controls.Documents.InlineCollection
            {
                new Avalonia.Controls.Documents.Run("■ X  ") { Foreground = new SolidColorBrush(Color.FromRgb(0xEE, 0x45, 0x45)) },
                new Avalonia.Controls.Documents.Run("■ Y  ") { Foreground = new SolidColorBrush(Color.FromRgb(0x66, 0xD1, 0x54)) },
                new Avalonia.Controls.Documents.Run("■ Z") { Foreground = new SolidColorBrush(Color.FromRgb(0x4D, 0x8C, 0xFA)) },
            },
        };
        Children.Add(_overlayInfo);
        Children.Add(_overlayAxes);

        _surface.DiagnosticMessage += msg => Dispatcher.UIThread.Post(() => DiagnosticMessage?.Invoke(msg));

        // Mientras haya mallas por subir, pide fotogramas desde el hilo de la interfaz (carga progresiva).
        _uploadPump = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) =>
        {
            if (_surface.HasPendingUploads || _meshBuildRunning)
            {
                Redraw();
                return;
            }
            _uploadPump!.Stop();
            // Las mallas ya están en la GPU: se devuelve al sistema la memoria temporal de generación.
            GC.Collect(2, GCCollectionMode.Forced, blocking: false, compacting: true);
        });
        ResetCamera();
    }

    private readonly DispatcherTimer _uploadPump;
    private volatile bool _meshBuildRunning;

    /// <summary>Bloque seleccionado con clic (null = ninguno).</summary>
    public event EventHandler<Int3?>? SelectionChanged;

    /// <summary>Bloque bajo el cursor (null = ninguno).</summary>
    public event EventHandler<Int3?>? HoverChanged;

    /// <summary>Mensajes de estado del renderizador (inicialización, mallas).</summary>
    public event Action<string>? DiagnosticMessage;

    public Int3? SelectedBlock => _surface.Selected;

    public bool ShowGrid
    {
        get => _surface.ShowGrid;
        set { _surface.ShowGrid = value; Redraw(); }
    }

    public bool ShowAxes
    {
        get => _surface.ShowAxes;
        set { _surface.ShowAxes = value; _overlayAxes.IsVisible = value; Redraw(); }
    }

    /// <summary>
    /// Dibujar los bloques con sus texturas y formas del juego (si hay modelos cargados, ver <see cref="BlockModelProvider"/>).
    /// Desactivado o en el modo comparación, se usan cajas de color.
    /// </summary>
    public bool UseTextures
    {
        get => _useTextures;
        set { if (_useTextures == value) return; _useTextures = value; RebuildMeshes(); }
    }
    private bool _useTextures = true;

    /// <summary>Indica si la malla actual se ha generado con texturas.</summary>
    public bool IsTextured => _models is not null;

    public bool ShowBounds
    {
        get => _surface.ShowBounds;
        set { _surface.ShowBounds = value; Redraw(); }
    }

    /// <summary>
    /// Carga (o descarga, con null) la construcción y genera sus mallas en segundo plano.
    /// Con <paramref name="keepCamera"/> se conserva el encuadre (cambio entre original y convertido).
    /// </summary>
    public void LoadSchematic(Schematic? schematic, bool keepCamera = false, IReadOnlyList<uint>? colorOverride = null)
    {
        bool sameSize = _schematic is { } prev && schematic is not null &&
                        prev.Width == schematic.Width && prev.Height == schematic.Height && prev.Length == schematic.Length;
        var keepSelection = keepCamera && sameSize ? _surface.Selected : null;
        _schematic = schematic;
        _colorOverride = colorOverride;
        _hidden = new HashSet<int>();
        _surface.Selected = null;
        _surface.Hovered = null;
        _surface.Highlighted = Array.Empty<Int3>();
        _surface.ModelSize = schematic is null ? null : new Int3(schematic.Width, schematic.Height, schematic.Length);
        _surface.OriginPoint = schematic?.Origin ?? Int3.Zero;
        _overlayInfo.Text = schematic is null ? "" : $"{schematic.Width} × {schematic.Height} × {schematic.Length}  (X × Y × Z)";
        RebuildMeshes();
        if (!(keepCamera && sameSize)) ResetCamera();
        if (keepSelection is not null) _surface.Selected = keepSelection;
        SelectionChanged?.Invoke(this, keepSelection);
    }

    private IReadOnlyList<uint>? _colorOverride;
    private HashSet<int> _hiddenPositions = new();

    /// <summary>Clic sobre el modelo (con el bloque, la cara y las teclas pulsadas). Lo gestiona el editor.</summary>
    public event EventHandler<BlockClickEventArgs>? BlockClicked;

    /// <summary>Regenera las mallas (p. ej. cuando cambian los colores de la base de datos).</summary>
    public void Refresh() => RebuildMeshes();

    /// <summary>Oculta bloques concretos (índices lineales) sin modificar la construcción.</summary>
    public void SetHiddenPositions(IEnumerable<int> linearIndices)
    {
        _hiddenPositions = linearIndices.ToHashSet();
        RebuildMeshes();
    }

    /// <summary>Muestra la selección del editor: bloques resaltados, bloque principal y región en curso.</summary>
    public void SetSelectionDisplay(IReadOnlyCollection<Int3> blocks, Int3? primary, (Int3 Min, Int3 Max)? regionBox)
    {
        _surface.Highlighted = blocks;
        _surface.Selected = primary;
        _surface.RegionBox = regionBox;
        Redraw();
    }

    /// <summary>
    /// Actualización parcial tras una edición: solo se regeneran las secciones que contienen las posiciones
    /// cambiadas (y las vecinas si el bloque está en un borde, por las caras ocultas).
    /// </summary>
    public void UpdatePositions(IReadOnlyCollection<Int3> positions)
    {
        var s = _schematic;
        if (s is null || positions.Count == 0) return;
        if (positions.Count > 200_000) { RebuildMeshes(); return; } // ediciones enormes: regeneración completa
        if (s.Palette.Count != _appearance.Length)
        {
            _appearance = SectionMeshBuilder.ResolvePalette(s, _hidden, _colorOverride);
            if (_models is not null && BlockModelProvider.Library is { } lib)
            {
                _models = SectionMeshBuilder.ResolveModels(s, lib);
                _surface.AtlasVersion = lib.AtlasVersion;
            }
        }
        var appearance = _appearance;
        var models = _models;
        var positioned = models is not null && BlockModelProvider.Library is { } plib ? SectionMeshBuilder.ResolvePositionModels(s, models, plib) : null;
        if (models is not null && BlockModelProvider.Library is { } atlasLib) _surface.AtlasVersion = atlasLib.AtlasVersion;
        int size = SectionMeshBuilder.SectionSize;
        var sections = new HashSet<Int3>();
        foreach (var p in positions)
        {
            for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            for (int dz = -1; dz <= 1; dz++)
            {
                var q = new Int3(p.X + dx, p.Y + dy, p.Z + dz);
                if (q.X < 0 || q.Y < 0 || q.Z < 0 || q.X >= s.Width || q.Y >= s.Height || q.Z >= s.Length) continue;
                sections.Add(new Int3(q.X / size, q.Y / size, q.Z / size));
            }
        }
        int generation = _surface.Generation;
        var hidden = _hiddenPositions;
        _meshBuildRunning = true;
        _uploadPump.Start();
        Task.Run(() =>
        {
            try
            {
                foreach (var section in sections)
                    _surface.EnqueueMesh(generation, SectionMeshBuilder.Build(s, appearance, section, hidden, models: models, positionModels: positioned)); // incluidas las vacías
            }
            finally { _meshBuildRunning = false; }
        });
    }

    /// <summary>Actualiza el punto de origen dibujado (ejes y bloque magenta) sin regenerar mallas.</summary>
    public void SetOriginMarker(Int3 origin)
    {
        _surface.OriginPoint = origin;
        Redraw();
    }

    /// <summary>Oculta los bloques cuyos índices de paleta se indican y regenera las mallas.</summary>
    public void SetHiddenPaletteIndices(IEnumerable<int> indices)
    {
        _hidden = indices.ToHashSet();
        if (_surface.Selected is { } s && !IsPickable(s.X, s.Y, s.Z))
        {
            _surface.Selected = null;
            SelectionChanged?.Invoke(this, null);
        }
        RebuildMeshes();
    }

    /// <summary>Resalta un conjunto de bloques (p. ej. todos los de un material).</summary>
    public void SetHighlighted(IReadOnlyCollection<Int3> blocks)
    {
        _surface.Highlighted = blocks;
        Redraw();
    }

    public void SelectBlock(Int3? block)
    {
        _surface.Selected = block;
        SelectionChanged?.Invoke(this, block);
        Redraw();
    }

    public void SetView(ViewPreset preset)
    {
        _surface.Camera.SetView(preset);
        FrameModel();
    }

    public void ResetCamera()
    {
        _surface.Camera.SetView(ViewPreset.Isometric);
        FrameModel();
    }

    /// <summary>Centra la cámara en la construcción sin cambiar el ángulo.</summary>
    public void FrameModel()
    {
        if (_schematic is { } s) _surface.Camera.Frame(Vector3.Zero, new Vector3(s.Width, s.Height, s.Length));
        else _surface.Camera.Frame(new Vector3(-8, 0, -8), new Vector3(8, 8, 8));
        Redraw();
    }

    private void Redraw() => _surface.RequestNextFrameRendering();

    private void RebuildMeshes()
    {
        _meshCts?.Cancel();
        int generation = _surface.BeginNewGeneration();
        var schematic = _schematic;
        if (schematic is null) { Redraw(); return; }

        _appearance = SectionMeshBuilder.ResolvePalette(schematic, _hidden, _colorOverride);
        var appearance = _appearance;
        var library = _useTextures && _colorOverride is null ? BlockModelProvider.Library : null;
        _models = library is null ? null : SectionMeshBuilder.ResolveModels(schematic, library);
        _surface.AtlasPixels = library?.AtlasPixels;
        _surface.AtlasVersion = library?.AtlasVersion ?? 0;
        var models = _models;
        var positioned = models is not null && BlockModelProvider.Library is { } plib ? SectionMeshBuilder.ResolvePositionModels(schematic, models, plib) : null;
        if (models is not null && BlockModelProvider.Library is { } atlasLib) _surface.AtlasVersion = atlasLib.AtlasVersion;
        var hiddenPositions = _hiddenPositions;
        var cts = new CancellationTokenSource();
        _meshCts = cts;
        var token = cts.Token;

        // Las secciones más cercanas al centro se generan primero (carga progresiva).
        var center = new Vector3(schematic.Width, schematic.Height, schematic.Length) / (2f * SectionMeshBuilder.SectionSize);
        var sections = SectionMeshBuilder.EnumerateSections(schematic, appearance)
            .OrderBy(s => Vector3.DistanceSquared(new Vector3(s.X, s.Y, s.Z), center))
            .ToList();

        _meshBuildRunning = true;
        _uploadPump.Start();
        Task.Run(() =>
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            long faces = 0;
            try
            {
                var options = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) };
                Parallel.ForEach(sections, options, section =>
                {
                    var mesh = SectionMeshBuilder.Build(schematic, appearance, section, hiddenPositions, models: models, positionModels: positioned);
                    Interlocked.Add(ref faces, mesh.FaceCount);
                    if (!mesh.IsEmpty) _surface.EnqueueMesh(generation, mesh);
                });
                var msg = $"Malla generada: {sections.Count:N0} secciones, {faces:N0} caras visibles en {sw.ElapsedMilliseconds:N0} ms.";
                Dispatcher.UIThread.Post(() => DiagnosticMessage?.Invoke(msg));
            }
            catch (OperationCanceledException)
            {
                // Sustituida por una regeneración más reciente.
            }
            finally
            {
                if (_meshCts == cts) _meshBuildRunning = false;
            }
        }, token);
    }

    private bool IsPickable(int x, int y, int z)
    {
        var s = _schematic;
        if (s is null) return false;
        int p = s.GetPaletteIndex(x, y, z);
        return p < _appearance.Length && _appearance[p].Kind != RenderKind.Invisible && !_hiddenPositions.Contains(s.IndexOf(x, y, z));
    }

    private Int3? Pick(Point point) => PickHit(point)?.Block;

    private VoxelHit? PickHit(Point point)
    {
        var s = _schematic;
        if (s is null || Bounds.Width < 1 || Bounds.Height < 1) return null;
        var (origin, dir) = _surface.Camera.ScreenRay((float)point.X, (float)point.Y, (float)Bounds.Width, (float)Bounds.Height);
        return VoxelRaycaster.Raycast(origin, dir, s.Width, s.Height, s.Length, IsPickable);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        var props = e.GetCurrentPoint(this).Properties;
        _pressPoint = _lastPoint = e.GetPosition(this);
        _moved = false;
        _dragging = true;
        _panning = props.IsRightButtonPressed || props.IsMiddleButtonPressed ||
                   (props.IsLeftButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Shift));
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        if (_dragging)
        {
            var d = p - _lastPoint;
            _lastPoint = p;
            if (Math.Abs(p.X - _pressPoint.X) + Math.Abs(p.Y - _pressPoint.Y) > 3) _moved = true;
            if (!_moved) return;
            if (_panning) _surface.Camera.Pan((float)d.X, (float)d.Y, (float)Bounds.Height);
            else _surface.Camera.Rotate((float)-d.X * 0.01f, (float)d.Y * 0.01f);
            Redraw();
            return;
        }

        var hover = Pick(p);
        if (hover != _surface.Hovered)
        {
            _surface.Hovered = hover;
            HoverChanged?.Invoke(this, hover);
            Redraw();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragging && !_moved && e.InitialPressMouseButton == MouseButton.Left)
        {
            var hit = PickHit(e.GetPosition(this));
            if (BlockClicked is { } handler) handler(this, new BlockClickEventArgs(hit?.Block, hit?.Normal ?? Int3.Zero, e.KeyModifiers));
            else SelectBlock(hit?.Block);
        }
        _dragging = false;
        _panning = false;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_surface.Hovered is not null)
        {
            _surface.Hovered = null;
            HoverChanged?.Invoke(this, null);
            Redraw();
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        _surface.Camera.Zoom(MathF.Pow(0.87f, (float)e.Delta.Y));
        Redraw();
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        switch (e.Key)
        {
            case Key.F: FrameModel(); break;
            case Key.D1 or Key.NumPad1: SetView(e.KeyModifiers.HasFlag(KeyModifiers.Control) ? ViewPreset.Back : ViewPreset.Front); break;
            case Key.D3 or Key.NumPad3: SetView(e.KeyModifiers.HasFlag(KeyModifiers.Control) ? ViewPreset.Left : ViewPreset.Right); break;
            case Key.D7 or Key.NumPad7: SetView(e.KeyModifiers.HasFlag(KeyModifiers.Control) ? ViewPreset.Bottom : ViewPreset.Top); break;
            case Key.D5 or Key.NumPad5: SetView(ViewPreset.Isometric); break;
            case Key.Escape: SelectBlock(null); break;
            default: return;
        }
        e.Handled = true;
    }
}

/// <summary>Clic sobre el modelo: bloque (null = ninguno), cara pulsada y teclas modificadoras.</summary>
public sealed record BlockClickEventArgs(Int3? Block, Int3 Normal, KeyModifiers Modifiers);
