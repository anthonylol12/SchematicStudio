using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SchematicStudio.BlockMatcher;
using SchematicStudio.ConversionEngine;
using SchematicStudio.Core.Analysis;
using SchematicStudio.Core.Model;
using SchematicStudio.Core.Versions;
using SchematicStudio.Renderer3D.Appearance;
using SchematicStudio.VersionDatabase;

namespace SchematicStudio.UI.ViewModels;

/// <summary>Modo del visor.</summary>
public enum DisplayMode { Original = 0, Converted = 1, Comparison = 2 }

/// <summary>Conversión entre versiones de Minecraft y sustitución de bloques.</summary>
public sealed partial class MainWindowViewModel
{
    private BlockDatabase? _db;
    private VersionConversion? _conversion;
    private SubstitutionRuleSet _rules = SubstitutionRuleSet.Load();
    private SchematicAnalysis? _originalAnalysis;

    /// <summary>Se dispara cuando cambia lo que debe mostrar el visor (modo, conversión o colores).</summary>
    public event Action? DisplayChanged;

    public ObservableCollection<GameVersion> GameVersions { get; } = new();
    public ObservableCollection<SubstitutionRowViewModel> Substitutions { get; } = new();

    [ObservableProperty] private GameVersion? _sourceVersion;
    [ObservableProperty] private GameVersion? _targetVersion;
    [ObservableProperty] private double _minSimilarity = 60;
    [ObservableProperty] private string _databaseStatus = "Cargando base de datos de bloques…";
    [ObservableProperty] private bool _isDatabaseReady;
    [ObservableProperty] private bool _isConverting;
    [ObservableProperty] private string? _conversionSummary;
    [ObservableProperty] private int _displayModeIndex;
    [ObservableProperty] private SubstitutionRowViewModel? _selectedSubstitution;
    [ObservableProperty] private bool _showOnlyChanges = true;

    public BlockDatabase? Database => _db;
    public bool HasConversion => _conversion is not null;
    public bool CanConvert => IsDatabaseReady && CurrentSchematic is not null && TargetVersion is not null && !IsConverting;
    public DisplayMode Mode => (DisplayMode)DisplayModeIndex;
    public bool IsComparison => Mode == DisplayMode.Comparison && HasConversion;
    public string RulesText => _rules.Count == 0 ? "Sin reglas personalizadas" : $"{_rules.Count} regla(s) personalizada(s) guardada(s)";
    public string MinSimilarityText => $"{MinSimilarity:0} %";
    public string ConversionsHeader => _conversion is null ? "Conversiones" : $"Conversiones ({_conversion.Entries.Count(e => e.Changed)})";

    /// <summary>Construcción que se ve en el visor (original o convertida).</summary>
    public Schematic? DisplayedSchematic => Mode == DisplayMode.Converted && _conversion is not null ? _conversion.Converted : CurrentSchematic;

    partial void OnIsDatabaseReadyChanged(bool value)
    {
        OnPropertyChanged(nameof(CanConvert));
        OnPropertyChanged(nameof(CanExport));
    }
    partial void OnIsConvertingChanged(bool value) => OnPropertyChanged(nameof(CanConvert));
    partial void OnTargetVersionChanged(GameVersion? value) => OnPropertyChanged(nameof(CanConvert));
    partial void OnMinSimilarityChanged(double value) => OnPropertyChanged(nameof(MinSimilarityText));
    partial void OnShowOnlyChangesChanged(bool value) => RebuildRows();

    partial void OnDisplayModeIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsComparison));
        RefreshDisplayedMaterials();
        ResetEditorForDisplay();
        DisplayChanged?.Invoke();
    }

    partial void OnSelectedSubstitutionChanged(SubstitutionRowViewModel? value)
    {
        if (value is null || CurrentSchematic is not { } s) return;
        var indices = value.Entry.PaletteIndices.ToHashSet();
        var found = s.Blocks.Find(indices.Contains).Take(20000).ToList();
        HighlightRequested?.Invoke(found);
        StatusText = $"{value.OriginalPretty}: {value.Entry.Count:N0} bloques resaltados en el modelo.";
    }

    // ------------------------------------------------------------------ base de datos

    public async Task InitializeDatabaseAsync()
    {
        var progress = new Progress<DatabaseBuildProgress>(p => DatabaseStatus = p.Stage + "…");
        try
        {
            var db = await BlockDatabaseBuilder.LoadOrBuildAsync(progress);
            _db = db;
            db.RegisterVersionNames();
            BlockAppearanceProvider.SetColorSource(name => db.Visual(name) is { } v ? (v.R, v.G, v.B) : null);

            GameVersions.Clear();
            foreach (var v in db.Versions.Reverse()) GameVersions.Add(v);
            TargetVersion = db.Find("1.12.2") ?? GameVersions.LastOrDefault();
            if (CurrentSchematic is { } s)
            {
                SourceVersion = db.ForDataVersion(s.DataVersion);
                // El archivo se analizó antes de conocer las versiones instaladas: se actualiza el texto de versión.
                var description = MinecraftVersions.Describe(s.DataVersion, s.VersionHint);
                var row = FileInfo.FirstOrDefault(r => r.Key == "Versión");
                if (row is not null) FileInfo[FileInfo.IndexOf(row)] = row with { Value = description };
            }

            int modern = db.Versions.Count(v => !v.IsLegacy);
            DatabaseStatus = $"{db.Versions.Count} versiones ({modern} desde los .jar instalados, {db.Versions.Count - modern} legacy) · {db.Visuals.Count:N0} colores medidos de {db.VisualsSource}";
            IsDatabaseReady = true;
            LibraryVersion = SourceVersion ?? GameVersions.FirstOrDefault(v => !v.IsLegacy) ?? GameVersions.FirstOrDefault();
            Log(LogLevel.Info, "Base de datos de bloques lista: " + DatabaseStatus);
            if (modern == 0)
                Log(LogLevel.Warning, "No se encontró ninguna versión moderna de Minecraft instalada. Instala versiones desde el launcher para poder convertir a ellas.");
            DisplayChanged?.Invoke(); // los colores del visor pasan a ser los medidos
            _ = LoadBlockModelsAsync(db);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            DatabaseStatus = "No se pudo crear la base de datos: " + ex.Message;
            Log(LogLevel.Error, DatabaseStatus);
        }
        finally
        {
            _databaseReady.TrySetResult();
        }
    }

    /// <summary>Se dispara cuando están listos los modelos y texturas del juego para el visor.</summary>
    public event Action? ModelsLoaded;

    /// <summary>Carga en segundo plano los modelos y texturas del .jar más reciente (solo lectura, solo en memoria).</summary>
    private async Task LoadBlockModelsAsync(BlockDatabase db)
    {
        var jars = BlockDatabaseBuilder.FindClientJars();
        var jar = jars.FirstOrDefault(j => Path.GetFileNameWithoutExtension(j) == db.VisualsSource) ?? jars.FirstOrDefault();
        if (jar is null) { Log(LogLevel.Info, "No hay ninguna versión de Minecraft instalada: el visor usará colores en lugar de texturas."); return; }
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var library = await Task.Run(() => BlockModels.BlockModelLibrary.Load(jar));
            Renderer3D.BlockModelProvider.Library = library;
            Log(LogLevel.Info, $"Texturas y modelos del juego cargados de {library.Source}: {library.BlockStateCount:N0} bloques, {library.ModelCount:N0} modelos, {library.TileCount:N0} texturas ({sw.ElapsedMilliseconds:N0} ms).");
            ModelsLoaded?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log(LogLevel.Warning, $"No se pudieron leer las texturas de {Path.GetFileName(jar)}: {ex.Message}. El visor usará colores.");
        }
    }

    private void OnSchematicChangedForConversion(Schematic? s)
    {
        _conversion = null;
        _editConverted = null;
        CreateEditSessions(original: true, converted: false);
        Substitutions.Clear();
        ConversionSummary = null;
        DisplayModeIndex = 0;
        if (s is not null && _db is not null) SourceVersion = _db.ForDataVersion(s.DataVersion);
        OnPropertyChanged(nameof(HasConversion));
        OnPropertyChanged(nameof(CanConvert));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(ConversionsHeader));
        OnPropertyChanged(nameof(IsComparison));
        // Si el modo ya era «Original», OnDisplayModeIndexChanged no se dispara: se prepara el editor aquí.
        ResetEditorForDisplay();
    }

    // ------------------------------------------------------------------ conversión

    [RelayCommand]
    private async Task ConvertAsync()
    {
        if (_db is null || CurrentSchematic is not { } s || TargetVersion is not { } target) return;
        var source = SourceVersion ?? _db.ForDataVersion(s.DataVersion) ?? target;
        IsConverting = true;
        StatusText = $"Convirtiendo de {source.Id} a {target.Id}…";
        try
        {
            var options = new ConversionOptions { MinSimilarity = MinSimilarity / 100.0, Rules = _rules };
            var db = _db;
            if (!target.IsLegacy && db.Schema(target) is null) StatusText = $"Obteniendo el catálogo oficial de bloques de {target.Id} (solo la primera vez)…";
            _conversion = await Task.Run(() =>
            {
                if (!target.IsLegacy && db.Schema(target) is null && db.EnsureSchema(target, out var err) is null)
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => Log(LogLevel.Warning, $"No se pudo generar el catálogo oficial de {target.Id}: {err}"));
                return VersionConversion.Run(s, source, target, db, options);
            });
            _originalAnalysis = Analysis;
            CreateEditSessions(original: false, converted: true);
            _conversionOutdatedWarned = false;
            AfterConversionChanged();
            var sum = _conversion.Summary();
            Log(LogLevel.Info, $"Conversión {source.Id} → {target.Id}: {sum.Kept:N0} conservados, {sum.Replaced:N0} sustituidos, {sum.NoEquivalent:N0} sin equivalencia ({sum.ConvertedPercent:0.0} %).");
            StatusText = sum.NoEquivalent == 0
                ? $"Convertido a {target.Id}: {sum.Replaced:N0} bloques sustituidos, todo compatible."
                : $"Convertido a {target.Id}: {sum.Replaced:N0} sustituidos · {sum.NoEquivalent:N0} sin equivalencia para revisar (en rojo en «Comparación»).";
            foreach (var e in _conversion.Entries.Where(e => e.NeedsReview))
                Log(LogLevel.Warning, $"Sin equivalencia en {target.Id}: {Formatting.PrettyName(e.Original)} ({e.Count:N0} bloques). {e.Note}");
            DisplayModeIndex = (int)DisplayMode.Converted;
            ResetEditorForDisplay(); // también al volver a convertir estando ya en «Convertido»
            DisplayChanged?.Invoke();
        }
        finally
        {
            IsConverting = false;
        }
    }

    private void AfterConversionChanged()
    {
        if (_conversion is null) return;
        var sum = _conversion.Summary();
        ConversionSummary =
            $"{_conversion.Source.Id} → {_conversion.Target.Id}\n" +
            $"Conservados: {sum.Kept:N0}\nSustituidos: {sum.Replaced:N0} (manuales: {sum.Manual:N0})\n" +
            $"Sin equivalencia: {sum.NoEquivalent:N0}\nConvertido: {sum.ConvertedPercent:0.0} %";
        RebuildRows();
        UpdateConversionStatistics(sum);
        MarkDirty();
        StatusText = sum.NoEquivalent == 0
            ? $"Convertido a {_conversion.Target.Id}: {sum.Replaced:N0} bloques sustituidos ({sum.Manual:N0} manuales), todo compatible."
            : $"Convertido a {_conversion.Target.Id}: {sum.Replaced:N0} sustituidos · {sum.NoEquivalent:N0} sin equivalencia para revisar (en rojo en «Comparación»).";
        RefreshDisplayedMaterials();
        OnPropertyChanged(nameof(HasConversion));
        OnPropertyChanged(nameof(ConversionsHeader));
        OnPropertyChanged(nameof(IsComparison));
    }

    private void UpdateConversionStatistics(ConversionSummary sum)
    {
        foreach (var old in Statistics.Where(r => r.Key.StartsWith("Conversión")).ToList()) Statistics.Remove(old);
        Statistics.Add(new KeyValueRow("Conversión: destino", _conversion!.Target.Id));
        Statistics.Add(new KeyValueRow("Conversión: conservados", sum.Kept.ToString("N0", CultureInfo.CurrentCulture)));
        Statistics.Add(new KeyValueRow("Conversión: sustituidos", sum.Replaced.ToString("N0", CultureInfo.CurrentCulture)));
        Statistics.Add(new KeyValueRow("Conversión: manuales", sum.Manual.ToString("N0", CultureInfo.CurrentCulture)));
        Statistics.Add(new KeyValueRow("Conversión: sin equivalencia", sum.NoEquivalent.ToString("N0", CultureInfo.CurrentCulture)));
        Statistics.Add(new KeyValueRow("Conversión: porcentaje", $"{sum.ConvertedPercent:0.0} %"));
    }

    private void RebuildRows()
    {
        var selected = SelectedSubstitution?.Entry.Original;
        Substitutions.Clear();
        if (_conversion is null) return;
        var bounds = PaletteBounds();
        foreach (var e in _conversion.Entries.Where(e => !ShowOnlyChanges || e.Changed || e.Status == SubstitutionStatus.PropertiesAdjusted))
            Substitutions.Add(new SubstitutionRowViewModel(e, _db!, _rules.Lookup(e.Original) == e.Replacement && e.Replacement is not null, OnRuleToggled)
            {
                Region = RegionText(e, bounds),
            });
        if (selected is not null) SelectedSubstitution = Substitutions.FirstOrDefault(r => r.Entry.Original == selected);
    }

    private Schematic? _boundsFor;
    private (Int3 Min, Int3 Max)?[] _paletteBounds = [];

    /// <summary>Caja que ocupa cada entrada de la paleta original (una sola pasada; se guarda hasta que cambie la construcción).</summary>
    private (Int3 Min, Int3 Max)?[] PaletteBounds()
    {
        if (CurrentSchematic is not { } s) return [];
        if (ReferenceEquals(_boundsFor, s) && _paletteBounds.Length == s.Palette.Count) return _paletteBounds;
        var b = new (Int3 Min, Int3 Max)?[s.Palette.Count];
        int def = s.Blocks.DefaultIndex;
        foreach (var p in s.Blocks.Find(v => v != def))
        {
            int i = s.GetPaletteIndex(p.X, p.Y, p.Z);
            b[i] = b[i] is { } r ? (Int3.Min(r.Min, p), Int3.Max(r.Max, p)) : (p, p);
        }
        _boundsFor = s;
        _paletteBounds = b;
        return b;
    }

    private static string RegionText(SubstitutionEntry e, (Int3 Min, Int3 Max)?[] bounds)
    {
        (Int3 Min, Int3 Max)? box = null;
        foreach (var i in e.PaletteIndices)
        {
            if (i >= bounds.Length || bounds[i] is not { } r) continue;
            box = box is { } x ? (Int3.Min(x.Min, r.Min), Int3.Max(x.Max, r.Max)) : r;
        }
        if (box is not { } bx) return "";
        return bx.Min == bx.Max ? $"{bx.Min.X}, {bx.Min.Y}, {bx.Min.Z}" : $"{bx.Min.X},{bx.Min.Y},{bx.Min.Z} → {bx.Max.X},{bx.Max.Y},{bx.Max.Z}";
    }

    private void RefreshDisplayedMaterials()
    {
        if (DisplayedSchematic is not { } s) return;
        var analysis = s == CurrentSchematic && Analysis is not null ? Analysis : SchematicAnalyzer.Analyze(s);
        ApplyMaterials(analysis, s);
    }

    /// <summary>Colores del modo comparación por índice de paleta de la construcción original.</summary>
    public IReadOnlyList<uint>? ComparisonColors()
    {
        if (_conversion is null || CurrentSchematic is not { } s) return null;
        var colors = new uint[s.Palette.Count];
        foreach (var e in _conversion.Entries)
            foreach (var i in e.PaletteIndices)
                colors[i] = SubstitutionRowViewModel.StatusColor(e.Status);
        return colors;
    }

    [RelayCommand]
    private async Task ChangeReplacementAsync(SubstitutionRowViewModel? row)
    {
        if (row is null || _conversion is null || _db is null || Dialogs is null) return;
        var similarity = new BlockSimilarity(_db);
        var target = _conversion.Target;
        var original = row.Entry.Original;
        var sameFamily = similarity.FindCandidates(original, target, 400).ToDictionary(c => c.Name);

        // Primero los de la misma forma (ordenados por similitud) y después todos los demás de la versión.
        var choices = new List<BlockChoice>();
        foreach (var c in sameFamily.Values.OrderByDescending(c => c.Score))
            choices.Add(BlockChoice.Create(c.Name, _db, $"{c.Percent} %", "misma forma"));
        foreach (var name in target.Blocks.Where(n => !sameFamily.ContainsKey(n)).OrderBy(n => n, StringComparer.Ordinal))
        {
            if (BlockShape.Classify(name) == ShapeClass.Technical) continue;
            var score = similarity.Score(original, name);
            choices.Add(BlockChoice.Create(name, _db, score is null ? "—" : $"{score.Percent} %", BlockShape.Classify(name).ToString()));
        }

        var picked = await Dialogs.PickBlockAsync(
            $"Sustituto para {row.OriginalPretty}",
            $"Bloques disponibles en {target.Id}. Los de la misma forma aparecen primero, ordenados por similitud.",
            choices);
        if (picked is null) return;

        _conversion.SetReplacement(row.Entry, picked);
        if (row.IsRule) SaveRule(original, picked);
        Log(LogLevel.Info, $"Sustitución manual: {Formatting.PrettyName(original)} → {Formatting.PrettyName(picked)} ({row.Entry.Count:N0} bloques).");
        AfterConversionChanged();
        DisplayChanged?.Invoke();
    }

    [RelayCommand]
    private void ResetReplacement(SubstitutionRowViewModel? row)
    {
        if (row is null || _conversion is null) return;
        _conversion.ResetEntry(row.Entry);
        AfterConversionChanged();
        DisplayChanged?.Invoke();
    }

    private void OnRuleToggled(SubstitutionRowViewModel row, bool isRule)
    {
        var e = row.Entry;
        if (isRule)
        {
            if (e.Replacement is null)
            {
                Log(LogLevel.Warning, $"No se puede guardar una regla para {row.OriginalPretty}: todavía no tiene sustituto.");
                return;
            }
            SaveRule(e.Original, e.Replacement);
        }
        else if (_rules.Remove(e.Original))
        {
            _rules.Save();
            Log(LogLevel.Info, $"Regla eliminada: {row.OriginalPretty}.");
        }
        OnPropertyChanged(nameof(RulesText));
    }

    private void SaveRule(string from, string to)
    {
        _rules.Set(from, to);
        _rules.Save();
        OnPropertyChanged(nameof(RulesText));
        Log(LogLevel.Info, $"Regla guardada: {Formatting.PrettyName(from)} → {Formatting.PrettyName(to)} (se aplicará en futuras conversiones).");
    }

    [RelayCommand]
    private async Task ExportRulesAsync()
    {
        if (Dialogs is null) return;
        var path = await Dialogs.PickSaveFileAsync("Exportar reglas de sustitución", "reglas_schematic_studio.json");
        if (path is null) return;
        _rules.Save(path);
        Log(LogLevel.Info, $"{_rules.Count} reglas exportadas a {path}");
    }

    [RelayCommand]
    private async Task ImportRulesAsync()
    {
        if (Dialogs is null) return;
        var path = await Dialogs.PickOpenFileAsync("Importar reglas de sustitución");
        if (path is null) return;
        var imported = SubstitutionRuleSet.Load(path);
        foreach (var r in imported.Rules) _rules.Set(r.From, r.To);
        _rules.Save();
        OnPropertyChanged(nameof(RulesText));
        Log(LogLevel.Info, $"{imported.Count} reglas importadas desde {path}");
    }

    [RelayCommand]
    private void ClearRules()
    {
        foreach (var r in _rules.Rules) _rules.Remove(r.From);
        _rules.Save();
        OnPropertyChanged(nameof(RulesText));
        RebuildRows();
        Log(LogLevel.Info, "Se han borrado todas las reglas personalizadas.");
    }

    // ------------------------------------------------------------------ información de bloque

    private BlockInfoViewModel CreateBlockInfo(Schematic s, Int3 p)
    {
        var state = s.GetBlock(p.X, p.Y, p.Z);
        string? availability = null, texture = null, alternative = null;
        if (_db is not null)
        {
            availability = _db.DescribeAvailability(BlockRenames.Normalize(state.Name));
            texture = state.IsEmpty ? "—" : _db.Visual(state.Name) is { } v ? $"{v.Texture} · {v.Hex}" : "Sin textura medida";
        }
        if (_conversion is not null && CurrentSchematic is { } original)
        {
            int originalIndex = original.GetPaletteIndex(p.X, p.Y, p.Z);
            if (_conversion.EntryForOriginalPalette(originalIndex) is { } e)
            {
                alternative = e.Status switch
                {
                    SubstitutionStatus.Kept => $"Se conserva en {_conversion.Target.Id}",
                    SubstitutionStatus.NoEquivalent => $"Sin equivalencia en {_conversion.Target.Id} — {e.Note}",
                    _ => $"{Formatting.PrettyName(e.Original)} → {(e.Replacement is null ? "?" : Formatting.PrettyName(e.Replacement))} ({SubstitutionRowViewModel.StatusName(e.Status)}, {e.Score:P0})",
                };
            }
        }
        return new BlockInfoViewModel(s, p, availability, texture, alternative);
    }
}

/// <summary>Fila de la tabla de sustituciones.</summary>
public sealed partial class SubstitutionRowViewModel : ObservableObject
{
    private readonly Action<SubstitutionRowViewModel, bool> _ruleToggled;

    public SubstitutionRowViewModel(SubstitutionEntry entry, BlockDatabase db, bool isRule, Action<SubstitutionRowViewModel, bool> ruleToggled)
    {
        Entry = entry;
        _isRule = isRule;
        _ruleToggled = ruleToggled;
        OriginalSwatch = Swatch(entry.Original, db);
        ReplacementSwatch = entry.Replacement is null ? Brushes.Transparent : Swatch(entry.Replacement, db);
    }

    public SubstitutionEntry Entry { get; }
    public string OriginalPretty => Formatting.PrettyName(Entry.Original);
    public string Original => Entry.Original;
    public string ReplacementPretty => Entry.Replacement is null ? "— revisar —" : Formatting.PrettyName(Entry.Replacement);
    public string Replacement => Entry.Replacement ?? "";
    public IBrush OriginalSwatch { get; }
    public IBrush ReplacementSwatch { get; }
    public string CountText => Entry.Count.ToString("N0", CultureInfo.CurrentCulture);
    public string ScoreText => Entry.Status is SubstitutionStatus.Kept or SubstitutionStatus.Renamed or SubstitutionStatus.PropertiesAdjusted ? "" : $"{Entry.Score * 100:0} %";
    public string StatusText => StatusName(Entry.Status);
    public IBrush StatusBrush => new SolidColorBrush(Color.FromUInt32(0xFF000000 | StatusColor(Entry.Status)));
    public string Note => Entry.Note ?? "";
    /// <summary>Zona del modelo (coordenadas mínima → máxima) que ocupan estos bloques.</summary>
    public string Region { get; init; } = "";
    public bool CanReset => Entry.Status is SubstitutionStatus.Manual or SubstitutionStatus.Rule;

    [ObservableProperty] private bool _isRule;
    partial void OnIsRuleChanged(bool value) => _ruleToggled(this, value);

    public static string StatusName(SubstitutionStatus s) => s switch
    {
        SubstitutionStatus.Kept => "Conservado",
        SubstitutionStatus.Renamed => "Renombrado",
        SubstitutionStatus.PropertiesAdjusted => "Propiedades ajustadas",
        SubstitutionStatus.Replaced => "Sustituido",
        SubstitutionStatus.Rule => "Regla",
        SubstitutionStatus.Manual => "Manual",
        _ => "Sin equivalencia",
    };

    /// <summary>Colores de estado (también los usa el modo comparación).</summary>
    public static uint StatusColor(SubstitutionStatus s) => s switch
    {
        SubstitutionStatus.Kept => 0x7E848C,
        SubstitutionStatus.Renamed or SubstitutionStatus.PropertiesAdjusted => 0x5FB86A,
        SubstitutionStatus.Replaced => 0xE8B341,
        SubstitutionStatus.Rule => 0xB07CF0,
        SubstitutionStatus.Manual => 0x3E90FF,
        _ => 0xF0504A,
    };

    private static IBrush Swatch(string name, BlockDatabase db)
    {
        if (db.Visual(name) is { } v) return new SolidColorBrush(Color.FromRgb(v.R, v.G, v.B));
        var a = BlockAppearanceProvider.Get(new BlockState(name));
        return new SolidColorBrush(Color.FromRgb((byte)(a.R * 255), (byte)(a.G * 255), (byte)(a.B * 255)));
    }
}

/// <summary>Opción del selector de bloques.</summary>
public sealed record BlockChoice(string Name, string Pretty, IBrush Swatch, string ScoreText, string Detail)
{
    public static BlockChoice Create(string name, BlockDatabase db, string score, string detail)
    {
        IBrush swatch = db.Visual(name) is { } v ? new SolidColorBrush(Color.FromRgb(v.R, v.G, v.B)) : Brushes.Gray;
        return new BlockChoice(name, Formatting.PrettyName(name), swatch, score, detail);
    }
}
