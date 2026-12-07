using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SchematicStudio.Core.Analysis;
using SchematicStudio.Core.Model;
using SchematicStudio.Core.Nbt;
using SchematicStudio.SchematicReader;
using SchematicStudio.UI.Services;

namespace SchematicStudio.UI.ViewModels;

/// <summary>Selectores de archivos y diálogos implementados por la ventana.</summary>
public interface IDialogService
{
    Task<string?> PickSchematicFileAsync();
    Task<string?> PickFolderAsync();
    Task ShowMessageAsync(string title, string message);
    Task<string?> PickBlockAsync(string title, string subtitle, IReadOnlyList<BlockChoice> choices);
    Task<string?> PickSaveFileAsync(string title, string suggestedName);
    Task<string?> PickOpenFileAsync(string title, string extension = ".json");
    Task<int> ChooseAsync(string title, string message, params string[] buttons);
    Task ShowExportDialogAsync(MainWindowViewModel vm);
}

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly SchematicImporter _importer = new();
    private CancellationTokenSource? _loadCts;
    private List<MaterialItemViewModel> _allMaterials = new();

    public MainWindowViewModel(AppSettings settings)
    {
        _settings = settings;
        foreach (var path in settings.RecentFiles) RecentFiles.Add(new RecentFileItem(path));
        if (settings.ExplorerFolder is { } folder && Directory.Exists(folder)) SetExplorerFolder(folder);
        Log(LogLevel.Info, $"Schematic Studio {AppVersion} — importar, ver, convertir, editar, transformar, exportar y proyectos.");
    }

    public AppSettings Settings => _settings;
    public IDialogService? Dialogs { get; set; }

    /// <summary>Se dispara cuando cambia la construcción cargada (null = ninguna).</summary>
    public event Action<Schematic?>? SchematicChanged;
    /// <summary>Índices de paleta que deben ocultarse en el visor.</summary>
    public event Action<IReadOnlyList<int>>? HiddenPaletteChanged;
    /// <summary>Bloques a resaltar en el visor.</summary>
    public event Action<IReadOnlyCollection<Int3>>? HighlightRequested;

    // ---------- Estado general ----------

    [ObservableProperty] private string _title = "Schematic Studio";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private string _statusText = "Listo. Abre un archivo .schem, .schematic, .litematic o .nbt.";
    [ObservableProperty] private string _hoverText = "";
    [ObservableProperty] private Schematic? _currentSchematic;
    [ObservableProperty] private SchematicAnalysis? _analysis;
    [ObservableProperty] private BlockInfoViewModel? _selectedBlock;
    [ObservableProperty] private string _materialFilter = "";
    [ObservableProperty] private MaterialItemViewModel? _selectedMaterial;

    public bool HasSchematic => CurrentSchematic is not null;
    public bool HasNoSchematic => CurrentSchematic is null;
    public bool HasSelection => SelectedBlock is not null;

    partial void OnCurrentSchematicChanged(Schematic? value)
    {
        OnPropertyChanged(nameof(HasSchematic));
        OnPropertyChanged(nameof(HasNoSchematic));
        OnSchematicChangedForConversion(value);
    }

    partial void OnSelectedBlockChanged(BlockInfoViewModel? value) => OnPropertyChanged(nameof(HasSelection));
    partial void OnMaterialFilterChanged(string value) => ApplyMaterialFilter();

    partial void OnSelectedMaterialChanged(MaterialItemViewModel? value)
    {
        if (value is null || DisplayedSchematic is not { } s)
        {
            HighlightRequested?.Invoke(Array.Empty<Int3>());
            return;
        }
        // Localiza en el modelo todos los bloques del material seleccionado.
        var indices = value.PaletteIndices.ToHashSet();
        var found = s.Blocks.Find(indices.Contains).Take(20000).ToList();
        HighlightRequested?.Invoke(found);
        StatusText = found.Count >= 20000
            ? $"{value.DisplayName}: mostrando los primeros 20.000 de {value.Count:N0} bloques resaltados."
            : $"{value.DisplayName}: {found.Count:N0} bloques resaltados.";
    }

    // ---------- Colecciones ----------

    public ObservableCollection<RecentFileItem> RecentFiles { get; } = new();
    public ObservableCollection<ExplorerItem> ExplorerFiles { get; } = new();
    public ObservableCollection<MaterialItemViewModel> Materials { get; } = new();
    public ObservableCollection<KeyValueRow> FileInfo { get; } = new();
    public ObservableCollection<KeyValueRow> Statistics { get; } = new();
    public ObservableCollection<StateCountRow> StateCounts { get; } = new();
    public ObservableCollection<LogEntry> LogEntries { get; } = new();
    public ObservableCollection<LogEntry> Warnings { get; } = new();
    public ObservableCollection<LogEntry> Errors { get; } = new();

    [ObservableProperty] private string? _explorerFolder;

    public string WarningsHeader => Warnings.Count == 0 ? "Advertencias" : $"Advertencias ({Warnings.Count})";
    public string ErrorsHeader => Errors.Count == 0 ? "Errores" : $"Errores ({Errors.Count})";

    // ---------- Registro ----------

    public void Log(LogLevel level, string message)
    {
        var entry = new LogEntry(DateTime.Now, level, message);
        LogEntries.Add(entry);
        if (level == LogLevel.Warning) Warnings.Add(entry);
        if (level == LogLevel.Error) Errors.Add(entry);
        OnPropertyChanged(nameof(WarningsHeader));
        OnPropertyChanged(nameof(ErrorsHeader));
    }

    [RelayCommand]
    private void ClearLog()
    {
        LogEntries.Clear();
        Warnings.Clear();
        Errors.Clear();
        OnPropertyChanged(nameof(WarningsHeader));
        OnPropertyChanged(nameof(ErrorsHeader));
    }

    // ---------- Apertura de archivos ----------

    [RelayCommand]
    private async Task OpenFileAsync()
    {
        if (Dialogs is null) return;
        var path = await Dialogs.PickSchematicFileAsync();
        if (path is not null) await LoadAsync(path);
    }

    [RelayCommand]
    private async Task OpenRecentAsync(RecentFileItem? item)
    {
        if (item is null) return;
        if (!item.Exists)
        {
            Log(LogLevel.Warning, $"El archivo reciente ya no existe: {item.Path}");
            RecentFiles.Remove(item);
            return;
        }
        await LoadAsync(item.Path);
    }

    [RelayCommand]
    private async Task OpenExplorerItemAsync(ExplorerItem? item)
    {
        if (item is not null) await LoadAsync(item.Path);
    }

    [RelayCommand]
    private void ClearRecent() => RecentFiles.Clear();

    [RelayCommand]
    private void CancelLoad() => _loadCts?.Cancel();

    public async Task LoadAsync(string path)
    {
        if (path.EndsWith(ProjectManager.ProjectFile.Extension, StringComparison.OrdinalIgnoreCase))
        {
            await LoadProjectAsync(path);
            return;
        }
        _loadCts?.Cancel();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        IsBusy = true;
        ProgressValue = 0;
        StatusText = $"Importando {Path.GetFileName(path)}…";
        Log(LogLevel.Info, $"Importando {path}");

        var progress = new Progress<ImportProgress>(p =>
        {
            if (cts.IsCancellationRequested) return;
            ProgressValue = p.Fraction * 100;
            StatusText = $"{p.Stage}… {p.Fraction:P0}";
        });

        try
        {
            var result = await _importer.ImportAsync(path, cts.Token, progress);
            if (cts.IsCancellationRequested) return;
            Apply(result);
            AddRecent(path);
        }
        catch (OperationCanceledException)
        {
            Log(LogLevel.Info, $"Importación cancelada: {Path.GetFileName(path)}");
            StatusText = "Importación cancelada.";
        }
        catch (Exception ex) when (ex is NbtFormatException or UnsupportedSchematicException or IOException
                                       or UnauthorizedAccessException or InvalidOperationException or FormatException
                                       or InvalidDataException or ArgumentOutOfRangeException)
        {
            Log(LogLevel.Error, $"No se pudo importar {Path.GetFileName(path)}: {ex.Message}");
            StatusText = "Error de importación. Consulta la pestaña Errores.";
            if (Dialogs is not null) await Dialogs.ShowMessageAsync("Error de importación", ex.Message);
        }
        finally
        {
            if (_loadCts == cts)
            {
                IsBusy = false;
                ProgressValue = 0;
            }
        }
    }

    private void Apply(ImportResult result)
    {
        var s = result.Schematic;
        var a = result.Analysis;
        CurrentSchematic = s;
        Analysis = a;
        SelectedBlock = null;
        SelectedMaterial = null;
        _projectPath = null;
        IsDirty = false;
        _changedSinceAutosave = false;
        UpdateTitle();

        FileInfo.Clear();
        void Info(string k, string v) => FileInfo.Add(new KeyValueRow(k, v));
        Info("Archivo", Path.GetFileName(s.SourcePath) ?? "");
        Info("Formato", SchematicFormatInfo.DisplayName(s.SourceFormat));
        Info("Compresión", result.Compression switch { NbtCompression.GZip => "GZip", NbtCompression.ZLib => "ZLib", _ => "Sin comprimir" });
        Info("Tamaño", Formatting.FileSize(result.FileSize));
        if (!string.IsNullOrWhiteSpace(s.Name)) Info("Nombre", s.Name!);
        if (!string.IsNullOrWhiteSpace(s.Author)) Info("Autor", s.Author!);
        Info("Versión", a.VersionDescription);
        Info("Dimensiones", $"{a.Width} × {a.Height} × {a.Length}");
        Info("Origen (pegado)", a.Origin.ToString());
        Info("Posición en el mundo", a.WorldOrigin?.ToString() ?? "No guardada");

        Statistics.Clear();
        void Stat(string k, string v) => Statistics.Add(new KeyValueRow(k, v));
        Stat("Dimensiones (X × Y × Z)", $"{a.Width} × {a.Height} × {a.Length}");
        Stat("Volumen", a.Volume.ToString("N0", CultureInfo.CurrentCulture));
        Stat("Bloques (sin aire)", a.TotalBlocks.ToString("N0", CultureInfo.CurrentCulture));
        Stat("Aire", a.AirCount.ToString("N0", CultureInfo.CurrentCulture));
        if (a.StructureVoidCount > 0) Stat("Posiciones vacías (structure void)", a.StructureVoidCount.ToString("N0", CultureInfo.CurrentCulture));
        Stat("Tipos de bloque", a.BlockTypes.Count.ToString(CultureInfo.CurrentCulture));
        Stat("Estados distintos", a.DistinctStates.ToString(CultureInfo.CurrentCulture));
        Stat("Entidades de bloque", a.BlockEntityCount.ToString(CultureInfo.CurrentCulture));
        Stat("Entidades", a.EntityCount.ToString(CultureInfo.CurrentCulture));
        Stat("Tiempo de importación", $"{result.Duration.TotalMilliseconds:N0} ms");

        StateCounts.Clear();
        foreach (var st in a.States.Take(500)) StateCounts.Add(new StateCountRow(st.State.ToString(), st.Count));

        ApplyMaterials(a, s);

        foreach (var w in result.Warnings) Log(LogLevel.Warning, w);
        Log(LogLevel.Info,
            $"Importado {Path.GetFileName(s.SourcePath)}: {SchematicFormatInfo.DisplayName(s.SourceFormat)}, " +
            $"{a.Width}×{a.Height}×{a.Length}, {a.TotalBlocks:N0} bloques, {a.BlockTypes.Count} tipos ({result.Duration.TotalMilliseconds:N0} ms).");
        StatusText = $"{a.TotalBlocks:N0} bloques · {a.BlockTypes.Count} tipos · {a.Width}×{a.Height}×{a.Length}";

        OnImportedForTransform(s);
        SchematicChanged?.Invoke(s);
    }

    /// <summary>Rellena la lista de materiales a partir del análisis de la construcción mostrada.</summary>
    private void ApplyMaterials(SchematicAnalysis analysis, Schematic schematic)
    {
        _allMaterials = analysis.BlockTypes
            .Select(t => new MaterialItemViewModel(t, schematic.Palette[t.PaletteIndices[0]], OnMaterialVisibilityChanged))
            .ToList();
        ApplyMaterialFilter();
    }

    private void ApplyMaterialFilter()
    {
        Materials.Clear();
        var filter = MaterialFilter.Trim();
        foreach (var m in _allMaterials)
        {
            if (filter.Length == 0 ||
                m.DisplayName.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                m.Id.Contains(filter, StringComparison.OrdinalIgnoreCase))
                Materials.Add(m);
        }
    }

    private void OnMaterialVisibilityChanged()
    {
        var hidden = _allMaterials.Where(m => !m.IsVisible).SelectMany(m => m.PaletteIndices).ToList();
        HiddenPaletteChanged?.Invoke(hidden);
        int count = _allMaterials.Count(m => !m.IsVisible);
        StatusText = count == 0 ? "Todos los materiales visibles." : $"{count} material(es) oculto(s) en el visor.";
    }

    [RelayCommand]
    private void ShowAllMaterials()
    {
        foreach (var m in _allMaterials.Where(m => !m.IsVisible)) m.IsVisible = true;
    }

    [RelayCommand]
    private void HideSelectedMaterial()
    {
        if (SelectedBlock is null) return;
        var m = _allMaterials.FirstOrDefault(x => x.Id == SelectedBlock.Id);
        if (m is not null) m.IsVisible = false;
    }

    [RelayCommand]
    private void SelectSameType()
    {
        if (SelectedBlock is null) return;
        SelectedMaterial = _allMaterials.FirstOrDefault(x => x.Id == SelectedBlock.Id);
    }

    // ---------- Selección ----------

    public void OnBlockSelected(Int3? pos)
    {
        if (pos is { } p && DisplayedSchematic is { } s && s.Contains(p.X, p.Y, p.Z))
        {
            SelectedBlock = CreateBlockInfo(s, p);
            StatusText = $"Seleccionado: {SelectedBlock.Id} en ({p})";
        }
        else
        {
            SelectedBlock = null;
        }
    }

    public void OnBlockHovered(Int3? pos)
    {
        if (pos is { } p && DisplayedSchematic is { } s && s.Contains(p.X, p.Y, p.Z))
            HoverText = $"{s.GetBlock(p.X, p.Y, p.Z).Name}   X {p.X}  Y {p.Y}  Z {p.Z}";
        else
            HoverText = "";
    }

    // ---------- Explorador ----------

    [RelayCommand]
    private async Task ChooseExplorerFolderAsync()
    {
        if (Dialogs is null) return;
        var folder = await Dialogs.PickFolderAsync();
        if (folder is not null) SetExplorerFolder(folder);
    }

    [RelayCommand]
    private void RefreshExplorer()
    {
        if (ExplorerFolder is not null) SetExplorerFolder(ExplorerFolder);
    }

    private void SetExplorerFolder(string folder)
    {
        ExplorerFolder = folder;
        _settings.ExplorerFolder = folder;
        ExplorerFiles.Clear();
        try
        {
            var files = Directory.EnumerateFiles(folder)
                .Where(SchematicImporter.IsSupportedExtension)
                .Select(f => new ExplorerItem(f, new System.IO.FileInfo(f).Length))
                .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var f in files) ExplorerFiles.Add(f);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log(LogLevel.Error, $"No se puede leer la carpeta {folder}: {ex.Message}");
        }
    }

    private void AddRecent(string path)
    {
        var existing = RecentFiles.FirstOrDefault(r => string.Equals(r.Path, path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) RecentFiles.Remove(existing);
        RecentFiles.Insert(0, new RecentFileItem(path));
        while (RecentFiles.Count > SettingsService.MaxRecentFiles) RecentFiles.RemoveAt(RecentFiles.Count - 1);
    }

    public void SaveSettings()
    {
        _settings.RecentFiles = RecentFiles.Select(r => r.Path).ToList();
        SettingsService.Save(_settings);
    }

    // ---------- Ayuda ----------

    [RelayCommand]
    private async Task ShowAboutAsync()
    {
        if (Dialogs is null) return;
        await Dialogs.ShowMessageAsync("Acerca de Schematic Studio",
            $"Schematic Studio {AppVersion}\n\n" +
            "Visualización, análisis, edición, transformación y conversión de construcciones de Minecraft.\n\n" +
            "Importación y exportación de .schem (Sponge v2/v3), .schematic, .litematic y .nbt en cualquier versión; " +
            "conversión entre versiones con sustitución por el bloque más parecido y reglas propias; editor 3D con deshacer/rehacer; " +
            "biblioteca de bloques; comparador; transformaciones (rotar, reflejar, mover, centrar, ajustar al suelo, recortar, origen); " +
            "proyectos .ssproj con recuperación automática; validación de archivos; visor 3D con las texturas y modelos del juego.");
    }

    /// <summary>Versión del programa (la del .csproj), sin el sufijo del commit: «0.8.2».</summary>
    public static string AppVersion { get; } =
        (System.Reflection.Assembly.GetEntryAssembly() ?? typeof(MainWindowViewModel).Assembly)
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion.Split('+')[0]
        ?? "?";
    [RelayCommand]
    private async Task ShowFormatsAsync()
    {
        if (Dialogs is null) return;
        await Dialogs.ShowMessageAsync("Formatos compatibles",
            "Importación:\n" +
            "• .schem — Sponge Schematic v1, v2 y v3 (WorldEdit 7+, FAWE)\n" +
            "• .schematic — MCEdit / WorldEdit 6 / Schematica (IDs legacy ≤ 1.12.2)\n" +
            "• .litematic — Litematica (varias regiones, se combinan)\n" +
            "• .nbt — Estructuras de Minecraft (bloque de estructuras)\n\n" +
            "El formato se detecta por el contenido, no por la extensión. El archivo original nunca se modifica.\n\n" +
            "Exportación (Archivo → Exportar…): a cualquiera de los 4 formatos y en cualquier versión instalada; se verifica releyendo el archivo y nunca se sobrescribe el original.");
    }
}
