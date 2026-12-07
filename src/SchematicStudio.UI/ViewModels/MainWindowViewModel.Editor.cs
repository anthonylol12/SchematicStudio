using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Input;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SchematicStudio.BlockEditor;
using SchematicStudio.BlockMatcher;
using SchematicStudio.Core.Analysis;
using SchematicStudio.Core.Model;
using SchematicStudio.MaterialLibrary;
using SchematicStudio.VersionDatabase;

namespace SchematicStudio.UI.ViewModels;

/// <summary>Editor 3D: selección, operaciones sobre bloques, historial y biblioteca de bloques (pincel).</summary>
public sealed partial class MainWindowViewModel
{
    private EditSession? _editOriginal;
    private EditSession? _editConverted;
    private Selection? _selection;
    private BlockClipboard? _clipboard;
    private readonly HashSet<int> _hiddenPositions = new();
    private Int3? _regionStart;
    private Int3 _lastClickNormal = new(0, 1, 0);
    private bool _conversionOutdatedWarned;
    private List<LibraryItemViewModel> _allLibrary = new();

    /// <summary>Posiciones modificadas: el visor regenera solo esas secciones.</summary>
    public event Action<IReadOnlyCollection<Int3>>? ModelEdited;
    /// <summary>Selección a mostrar en el visor: bloques, bloque principal y región en curso.</summary>
    public event Action<IReadOnlyCollection<Int3>, Int3?, (Int3 Min, Int3 Max)?>? SelectionDisplayChanged;
    public event Action<IReadOnlyCollection<int>>? HiddenPositionsChanged;

    public ObservableCollection<string> HistoryItems { get; } = new();
    public ObservableCollection<LibraryItemViewModel> LibraryItems { get; } = new();
    public IReadOnlyList<string> LibraryCategories { get; } =
        new[] { "Todas" }.Concat(Enum.GetValues<BlockCategory>().Select(BlockLibrary.CategoryName)).ToList();

    [ObservableProperty] private string _selectionText = "Sin selección";
    [ObservableProperty] private bool _hasBlockSelection;
    [ObservableProperty] private string _librarySearch = "";
    [ObservableProperty] private int _libraryCategoryIndex;
    [ObservableProperty] private GameVersion? _libraryVersion;
    [ObservableProperty] private LibraryItemViewModel? _brush;

    /// <summary>
    /// Elemento marcado en la lista de la biblioteca. Es distinto del pincel: al filtrar, la lista deja la selección
    /// vacía si el elemento ya no aparece, y antes eso borraba el pincel elegido.
    /// </summary>
    [ObservableProperty] private LibraryItemViewModel? _librarySelection;

    partial void OnLibrarySelectionChanged(LibraryItemViewModel? value)
    {
        if (value is not null) Brush = value;
    }

    [ObservableProperty] private string _regionHint = "";

    /// <summary>«1 bloque» / «N bloques» para los mensajes del editor (antes «Borrados 1 bloques»).</summary>
    private static string Blocks(int n) => n == 1 ? "1 bloque" : $"{n:N0} bloques";

    public bool CanUndo => ActiveEdit?.CanUndo == true;
    public bool CanRedo => ActiveEdit?.CanRedo == true;
    public bool HasClipboard => _clipboard is not null;
    public bool HasBrush => Brush is not null;
    public string BrushText => Brush is null ? "Pincel: ninguno (elige un bloque en «Biblioteca»)" : $"Pincel: {Brush.DisplayName}";
    public bool CanEdit => Mode != DisplayMode.Comparison && DisplayedSchematic is not null;

    private EditSession? ActiveEdit => Mode switch
    {
        DisplayMode.Original => _editOriginal,
        DisplayMode.Converted => _editConverted,
        _ => null,
    };

    partial void OnBrushChanged(LibraryItemViewModel? value)
    {
        OnPropertyChanged(nameof(HasBrush));
        OnPropertyChanged(nameof(BrushText));
        // Pincel elegido desde el modelo («Usar como pincel»): se marca también en la lista si aparece.
        if (LibrarySelection?.Id != value?.Id)
            LibrarySelection = value is null ? null : LibraryItems.FirstOrDefault(i => i.Id == value.Id);
    }

    partial void OnLibrarySearchChanged(string value) => FilterLibrary();
    partial void OnLibraryCategoryIndexChanged(int value) => FilterLibrary();
    partial void OnLibraryVersionChanged(GameVersion? value) => BuildLibrary();

    // ------------------------------------------------------------------ ciclo de vida

    /// <summary>Se llama cuando cambia lo que se muestra (otro archivo, otra conversión u otro modo).</summary>
    private void ResetEditorForDisplay()
    {
        if (DisplayedSchematic is { } s) _selection = new Selection(s.Width, s.Height, s.Length);
        else _selection = null;
        _regionStart = null;
        RegionHint = "";
        _hiddenPositions.Clear();
        HiddenPositionsChanged?.Invoke(Array.Empty<int>());
        PublishSelection();
        RefreshHistory();
        // La biblioteca muestra los bloques de la versión que se está editando.
        if (_db is not null)
        {
            var version = Mode == DisplayMode.Converted && _conversion is not null ? _conversion.Target : SourceVersion;
            if (version is not null && version != LibraryVersion) LibraryVersion = version;
        }
        OnPropertyChanged(nameof(CanEdit));
    }

    private void CreateEditSessions(bool original, bool converted)
    {
        if (original)
        {
            _editOriginal = new EditSession(() => CurrentSchematic);
            _editOriginal.Applied += (op, changes) => OnEdited(changes, isConverted: false);
            _conversionOutdatedWarned = false;
        }
        if (converted)
        {
            _editConverted = new EditSession(() => _conversion?.Converted);
            _editConverted.Applied += (op, changes) =>
            {
                foreach (var c in changes) _conversion?.SetBlockOverride(c.Position, c.New, c.NewEntity);
                OnEdited(changes, isConverted: true);
            };
        }
    }

    private void OnEdited(IReadOnlyList<BlockChange> changes, bool isConverted)
    {
        ModelEdited?.Invoke(changes.Select(c => c.Position).ToList());
        MarkDirty();
        if (DisplayedSchematic is { } s) _selection?.RemoveEmpty(s);
        if (!isConverted && _conversion is not null && !_conversionOutdatedWarned)
        {
            _conversionOutdatedWarned = true;
            Log(LogLevel.Warning, "Has editado el original: la conversión ya hecha no incluye esos cambios. Vuelve a pulsar «Convertir» para actualizarla.");
        }
        RefreshHistory();
        PublishSelection();
        // El panel «Propiedades del bloque» mostraba el bloque de antes al reemplazarlo, borrarlo o deshacer.
        if (SelectedBlock is { } shown && changes.Any(c => c.Position == shown.Position)) OnBlockSelected(shown.Position);
        _ = RefreshStatisticsAfterEditAsync();
    }

    private async Task RefreshStatisticsAfterEditAsync()
    {
        if (DisplayedSchematic is not { } s) return;
        var analysis = await Task.Run(() => SchematicAnalyzer.Analyze(s));
        if (s != DisplayedSchematic) return;
        ApplyMaterials(analysis, s);
        void Set(string key, string value)
        {
            var row = Statistics.FirstOrDefault(r => r.Key == key);
            if (row is null) Statistics.Add(new KeyValueRow(key, value));
            else Statistics[Statistics.IndexOf(row)] = row with { Value = value };
        }
        Set("Bloques (sin aire)", analysis.TotalBlocks.ToString("N0", CultureInfo.CurrentCulture));
        Set("Aire", analysis.AirCount.ToString("N0", CultureInfo.CurrentCulture));
        Set("Tipos de bloque", analysis.BlockTypes.Count.ToString(CultureInfo.CurrentCulture));
        Set("Estados distintos", analysis.DistinctStates.ToString(CultureInfo.CurrentCulture));
        Set("Entidades de bloque", analysis.BlockEntityCount.ToString(CultureInfo.CurrentCulture));
        Set("Bloques modificados manualmente", ((_editOriginal?.ModifiedPositions ?? 0) + (_editConverted?.ModifiedPositions ?? 0)).ToString("N0", CultureInfo.CurrentCulture));
        StateCounts.Clear();
        foreach (var st in analysis.States.Take(500)) StateCounts.Add(new StateCountRow(st.State.ToString(), st.Count));
    }

    private void RefreshHistory()
    {
        HistoryItems.Clear();
        if (ActiveEdit is { } e)
        {
            foreach (var op in e.History) HistoryItems.Add(op.ToString());
            if (e.NextRedo is { } next) HistoryItems.Add($"(deshecho) {next}");
        }
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    // ------------------------------------------------------------------ selección con el ratón

    /// <summary>
    /// Clic en el visor: sin teclas = seleccionar un bloque · Ctrl = añadir/quitar · Mayús = todos los del mismo tipo ·
    /// Alt = esquina de región (dos clics). Un clic en vacío quita la selección.
    /// </summary>
    public void OnBlockClicked(Int3? block, Int3 normal, KeyModifiers mods)
    {
        if (DisplayedSchematic is not { } s || _selection is null) return;
        bool ctrl = mods.HasFlag(KeyModifiers.Control), shift = mods.HasFlag(KeyModifiers.Shift), alt = mods.HasFlag(KeyModifiers.Alt);
        if (block is null)
        {
            if (!ctrl) { _selection.Clear(); _regionStart = null; RegionHint = ""; }
            PublishSelection();
            OnBlockSelected(null);
            return;
        }
        var p = block.Value;
        _lastClickNormal = normal == Int3.Zero ? new Int3(0, 1, 0) : normal;

        if (alt)
        {
            if (_regionStart is null)
            {
                _regionStart = p;
                RegionHint = $"Región: primera esquina en ({p}). Alt+clic en la esquina opuesta.";
            }
            else
            {
                var (min, max) = Selection.Box(_regionStart.Value, p);
                _selection.SelectBox(s, min, max, add: ctrl);
                RegionHint = $"Región {max.X - min.X + 1}×{max.Y - min.Y + 1}×{max.Z - min.Z + 1}";
                _regionStart = null;
            }
        }
        else if (shift)
        {
            var name = s.GetBlock(p.X, p.Y, p.Z).Name;
            _selection.SelectWhere(s, b => b.Name == name, add: ctrl);
        }
        else if (ctrl) _selection.Toggle(p);
        else _selection.SelectSingle(p);

        PublishSelection();
        OnBlockSelected(_selection.Primary ?? p);
    }

    private void PublishSelection()
    {
        var sel = _selection;
        int count = sel?.Count ?? 0;
        HasBlockSelection = count > 0;
        var bounds = sel?.Bounds();
        SelectionText = count == 0 ? "Sin selección"
            : bounds is { } b ? $"{count:N0} bloque(s) · caja {b.Max.X - b.Min.X + 1}×{b.Max.Y - b.Min.Y + 1}×{b.Max.Z - b.Min.Z + 1}"
            : $"{count:N0} bloque(s)";
        IReadOnlyCollection<Int3> shown = count <= 1 ? Array.Empty<Int3>() : sel!.Positions.Take(20000).ToList();
        (Int3, Int3)? region = _regionStart is { } r ? (r, r) : null;
        SelectionDisplayChanged?.Invoke(shown, sel?.Primary, region);
    }

    /// <summary>Vuelve a enviar la selección al visor (tras recargar el modelo).</summary>
    public void RefreshSelectionDisplay()
    {
        PublishSelection();
        if (_hiddenPositions.Count > 0) HiddenPositionsChanged?.Invoke(_hiddenPositions.ToList());
    }

    private List<Int3> SelectedPositions() => _selection?.Positions.ToList() ?? new List<Int3>();

    private bool EnsureEditable()
    {
        if (CanEdit) return true;
        StatusText = "La comparación es solo para ver: cambia a «Original» o «Convertido» para editar.";
        return false;
    }

    // ------------------------------------------------------------------ comandos

    [RelayCommand]
    private void Undo()
    {
        if (ActiveEdit?.Undo() is { } op) StatusText = $"Deshecho: {op.Description}";
    }

    [RelayCommand]
    private void Redo()
    {
        if (ActiveEdit?.Redo() is { } op) StatusText = $"Rehecho: {op.Description}";
    }

    [RelayCommand]
    private void SelectAll()
    {
        if (DisplayedSchematic is not { } s || _selection is null) return;
        _selection.SelectWhere(s, _ => true, add: false);
        PublishSelection();
    }

    [RelayCommand]
    private void ClearBlockSelection()
    {
        _selection?.Clear();
        _regionStart = null;
        RegionHint = "";
        PublishSelection();
        OnBlockSelected(null);
    }

    [RelayCommand]
    private void SelectSameTypeAsPrimary()
    {
        if (DisplayedSchematic is not { } s || _selection?.Primary is not { } p) return;
        var name = s.GetBlock(p.X, p.Y, p.Z).Name;
        _selection.SelectWhere(s, b => b.Name == name, add: false);
        PublishSelection();
    }

    [RelayCommand]
    private void DeleteSelection()
    {
        if (!EnsureEditable() || ActiveEdit is not { } e) return;
        var positions = SelectedPositions();
        if (positions.Count == 0) return;
        if (e.Delete(positions) is { } op) { StatusText = $"Borrados {Blocks(op.Changes.Count)} (Ctrl+Z para deshacer)."; Log(LogLevel.Info, StatusText); }
    }

    [RelayCommand]
    private void ReplaceSelection()
    {
        if (!EnsureEditable() || ActiveEdit is not { } e) return;
        if (Brush is null) { StatusText = "Elige primero un bloque como pincel en la pestaña «Biblioteca»."; return; }
        var positions = SelectedPositions();
        if (positions.Count == 0) { StatusText = "Selecciona los bloques que quieres reemplazar."; return; }
        var brush = Brush.Id;
        if (e.Replace(positions, b => MapToBrush(b, brush), $"Reemplazar por {Brush.DisplayName}") is { } op)
        {
            StatusText = $"Reemplazados {Blocks(op.Changes.Count)} por {Brush.DisplayName}.";
            Log(LogLevel.Info, StatusText);
        }
    }

    /// <summary>Nuevo estado con el bloque del pincel, conservando orientación y demás propiedades si tienen sentido.</summary>
    private BlockState MapToBrush(BlockState original, string brush)
    {
        var schema = _db is not null && LibraryVersion is { } v ? _db.Schema(v) : null;
        var state = BlockShape.Classify(original.Name) != BlockShape.Classify(brush) || _db is null
            ? new BlockState(brush)
            : new BlockState(brush, original.Properties.Where(p => _db.HasProperty(brush, p.Key) ?? true));
        if (schema is null) return state;
        // Las propiedades que el original no aporta toman el valor por defecto del juego: sin ellas el bloque quedaba
        // como «bone_block» (sin axis), un estado distinto de «bone_block[axis=y]» en las estadísticas y que al
        // exportar a 1.12.2 se avisaba como no representable.
        return schema.WithDefaults(schema.Sanitize(state));
    }

    [RelayCommand]
    private void CopySelection()
    {
        if (DisplayedSchematic is not { } s) return;
        _clipboard = BlockClipboard.From(s, SelectedPositions());
        OnPropertyChanged(nameof(HasClipboard));
        StatusText = _clipboard is null ? "No hay bloques seleccionados." : $"Copiados {Blocks(_clipboard.Blocks.Count)} ({_clipboard.Size}).";
    }

    /// <summary>Pega con la esquina mínima junto a la cara del bloque principal en la que se hizo clic.</summary>
    [RelayCommand]
    private void Paste()
    {
        if (!EnsureEditable() || ActiveEdit is not { } e || _clipboard is null) return;
        if (_selection?.Primary is not { } p) { StatusText = "Haz clic en un bloque: se pegará junto a la cara en la que hagas clic."; return; }
        var at = p + _lastClickNormal;
        if (e.Paste(_clipboard, at, out var clipped) is { } op)
        {
            StatusText = $"Pegados {Blocks(op.Changes.Count)} en ({at})." + (clipped > 0 ? $" {clipped:N0} quedaban fuera de la construcción y se omitieron." : "");
            Log(clipped > 0 ? LogLevel.Warning : LogLevel.Info, StatusText);
        }
    }

    /// <summary>Duplica la selección al lado (dirección X+, X-, Y+, Y-, Z+ o Z-), justo a continuación de su caja.</summary>
    [RelayCommand]
    private void Duplicate(string? direction)
    {
        if (!EnsureEditable() || ActiveEdit is not { } e || _selection?.Bounds() is not { } b) return;
        var size = b.Max - b.Min + new Int3(1, 1, 1);
        var offset = direction switch
        {
            "X-" => new Int3(-size.X, 0, 0),
            "Y+" => new Int3(0, size.Y, 0),
            "Y-" => new Int3(0, -size.Y, 0),
            "Z+" => new Int3(0, 0, size.Z),
            "Z-" => new Int3(0, 0, -size.Z),
            _ => new Int3(size.X, 0, 0),
        };
        if (e.Duplicate(SelectedPositions(), offset, out var clipped) is { } op)
        {
            StatusText = $"{op.Description}: {Blocks(op.Changes.Count)}." + (clipped > 0 ? $" {clipped:N0} bloques quedaban fuera y se omitieron." : "");
            Log(clipped > 0 ? LogLevel.Warning : LogLevel.Info, StatusText);
        }
    }

    [RelayCommand]
    private void HideSelection()
    {
        if (DisplayedSchematic is not { } s || _selection is null || _selection.IsEmpty) return;
        foreach (var p in _selection.Positions) _hiddenPositions.Add(s.IndexOf(p.X, p.Y, p.Z));
        HiddenPositionsChanged?.Invoke(_hiddenPositions.ToList());
        StatusText = $"{Blocks(_hiddenPositions.Count)} ocultos en el visor (no se modifican). «Mostrar todo» para verlos.";
        _selection.Clear();
        PublishSelection();
    }

    [RelayCommand]
    private void ShowAllBlocks()
    {
        _hiddenPositions.Clear();
        HiddenPositionsChanged?.Invoke(Array.Empty<int>());
        ShowAllMaterials();
        StatusText = "Todos los bloques visibles.";
    }

    /// <summary>Toma el bloque principal seleccionado como pincel (cuentagotas).</summary>
    [RelayCommand]
    private void UseSelectedAsBrush()
    {
        if (DisplayedSchematic is not { } s || _selection?.Primary is not { } p) return;
        var id = s.GetBlock(p.X, p.Y, p.Z).Name;
        Brush = _allLibrary.FirstOrDefault(i => i.Id == id) ?? new LibraryItemViewModel(new LibraryBlock(id, BlockLibrary.Pretty(id),
            BlockLibrary.Categorize(id), BlockShape.Classify(id), _db?.Visual(id), _db?.DescribeAvailability(id) ?? ""));
        StatusText = $"Pincel: {Brush.DisplayName}";
    }

    // ------------------------------------------------------------------ biblioteca

    private void BuildLibrary()
    {
        if (_db is null || LibraryVersion is null) return;
        _allLibrary = BlockLibrary.For(LibraryVersion, _db).Select(b => new LibraryItemViewModel(b)).ToList();
        FilterLibrary();
    }

    private void FilterLibrary()
    {
        LibraryItems.Clear();
        var q = LibrarySearch.Trim();
        var category = LibraryCategoryIndex <= 0 ? (BlockCategory?)null : (BlockCategory)(LibraryCategoryIndex - 1);
        foreach (var item in _allLibrary)
        {
            if (category is not null && item.Block.Category != category) continue;
            if (q.Length > 0 && !item.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) && !item.Id.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
            LibraryItems.Add(item);
        }
        // Se vuelve a marcar el pincel en la lista si sigue visible (filtrar no lo cambia).
        LibrarySelection = Brush is { } b ? LibraryItems.FirstOrDefault(i => i.Id == b.Id) : null;
    }
}

/// <summary>Elemento de la biblioteca de bloques.</summary>
public sealed class LibraryItemViewModel(LibraryBlock block)
{
    public LibraryBlock Block { get; } = block;
    public string Id => Block.Id;
    public string DisplayName => Block.DisplayName;
    public string CategoryText => BlockLibrary.CategoryName(Block.Category);
    public string Availability => Block.Availability;
    public string Detail => $"{CategoryText} · desde {Availability}";
    public IBrush Swatch { get; } = block.Visual is { } v ? new SolidColorBrush(Color.FromRgb(v.R, v.G, v.B)) : Brushes.Gray;
}
