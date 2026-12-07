using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SchematicStudio.ConversionEngine;
using SchematicStudio.Core.Analysis;
using SchematicStudio.Core.Model;
using SchematicStudio.Core.Nbt;
using SchematicStudio.ProjectManager;
using SchematicStudio.SchematicReader;
using SchematicStudio.UI.Services;

namespace SchematicStudio.UI.ViewModels;

/// <summary>
/// Proyectos .ssproj (guardar/abrir el trabajo completo) y recuperación automática: cada 2 minutos, si hay cambios,
/// se guarda una copia en %APPDATA%\SchematicStudio\recovery. Si la aplicación se cierra de forma inesperada,
/// al volver a abrirla se ofrece recuperarla. Al cerrar normalmente, la copia se borra.
/// </summary>
public sealed partial class MainWindowViewModel
{
    private string? _projectPath;
    private readonly TaskCompletionSource _databaseReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Avalonia.Threading.DispatcherTimer? _autosaveTimer;
    private bool _changedSinceAutosave;

    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private bool _hasRecovery;

    public string? ProjectPath => _projectPath;

    /// <summary>
    /// Carpeta donde se abren los diálogos de guardar: la del proyecto o la del archivo abierto (antes siempre Documentos).
    /// </summary>
    public string? DocumentFolder =>
        new[] { _projectPath, CurrentSchematic?.SourcePath }
            .Select(p => string.IsNullOrEmpty(p) ? null : Path.GetDirectoryName(p))
            .FirstOrDefault(d => !string.IsNullOrEmpty(d) && Directory.Exists(d));

    public static string RecoveryDirectory => Path.Combine(SettingsService.SettingsDirectory, "recovery");
    private static string LockPath(int pid) => Path.Combine(RecoveryDirectory, $"session_{pid}.lock");
    private static string AutosavePath(int pid) => Path.Combine(RecoveryDirectory, $"autosave_{pid}{ProjectFile.Extension}");

    partial void OnIsDirtyChanged(bool value) => UpdateTitle();

    /// <summary>Marca el trabajo como modificado (proyecto sin guardar y copia de recuperación pendiente).</summary>
    private void MarkDirty()
    {
        if (CurrentSchematic is null) return;
        IsDirty = true;
        _changedSinceAutosave = true;
    }

    private void UpdateTitle()
    {
        var name = _projectPath is not null ? Path.GetFileName(_projectPath)
            : CurrentSchematic?.SourcePath is { } p ? Path.GetFileName(p) : null;
        Title = name is null ? "Schematic Studio" : $"{(IsDirty ? "● " : "")}{name} — Schematic Studio";
    }

    // ------------------------------------------------------------------ guardar / abrir

    [RelayCommand]
    private async Task SaveProjectAsync()
    {
        if (_projectPath is null) await SaveProjectAsAsync();
        else await SaveProjectToAsync(_projectPath);
    }

    [RelayCommand]
    private async Task SaveProjectAsAsync()
    {
        if (CurrentSchematic is not { } s || Dialogs is null) return;
        var suggested = Path.GetFileNameWithoutExtension(_projectPath ?? s.SourcePath ?? s.Name ?? "proyecto") + ProjectFile.Extension;
        var path = await Dialogs.PickSaveFileAsync("Guardar proyecto de Schematic Studio", suggested);
        if (path is null) return;
        if (!path.EndsWith(ProjectFile.Extension, StringComparison.OrdinalIgnoreCase)) path += ProjectFile.Extension;
        await SaveProjectToAsync(path);
    }

    public async Task<bool> SaveProjectToAsync(string path)
    {
        if (CurrentSchematic is not { } s) return false;
        if (s.SourcePath is { } src && string.Equals(Path.GetFullPath(src), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
        {
            Log(LogLevel.Error, "No se puede guardar el proyecto encima del archivo original.");
            return false;
        }
        var info = BuildProjectInfo();
        IsBusy = true;
        StatusText = $"Guardando {Path.GetFileName(path)}…";
        try
        {
            var history = CurrentHistory(out int dropped);
            var entities = _conversion?.EntityOverrides;
            var steps = TransformStepsToSave();
            await Task.Run(() => ProjectFile.Save(path, s, info, history, entities, steps));
            if (dropped > 0) Log(LogLevel.Info, $"El historial era muy grande: se han guardado las ediciones más recientes ({dropped} operaciones antiguas no se guardan).");
            _projectPath = path;
            IsDirty = false;
            UpdateTitle();
            AddRecent(path);
            SetFileInfo("Proyecto", Path.GetFileName(path));
            Log(LogLevel.Info, $"Proyecto guardado: {path}");
            StatusText = $"Proyecto guardado: {Path.GetFileName(path)}";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log(LogLevel.Error, $"No se pudo guardar el proyecto: {ex.Message}");
            if (Dialogs is not null) await Dialogs.ShowMessageAsync("Error al guardar", ex.Message);
            return false;
        }
        finally { IsBusy = false; }
    }

    /// <summary>Historial de deshacer/rehacer del original (las correcciones sobre la conversión se guardan aparte).</summary>
    private ProjectHistory CurrentHistory(out int dropped)
    {
        dropped = 0;
        if (_editOriginal is not { } e) return ProjectHistory.Empty;
        return new ProjectHistory(e.History, e.RedoStack).Trim(out dropped);
    }

    /// <summary>Construcciones anteriores a cada transformación, de la más antigua a la más reciente (para deshacerlas al reabrir).</summary>
    private List<(Schematic Model, string Description)> TransformStepsToSave() =>
        _transformUndo.Reverse().Select(t => (t.Schematic, t.Description)).ToList();

    private ProjectInfo BuildProjectInfo()
    {
        var s = CurrentSchematic!;
        ConversionState? conversion = null;
        if (_conversion is { } c)
        {
            conversion = new ConversionState
            {
                SourceVersion = c.Source.Id,
                TargetVersion = c.Target.Id,
                MinSimilarity = c.Options.MinSimilarity,
                ManualChoices = c.Entries.Where(e => e.Status == SubstitutionStatus.Manual && e.Replacement is not null)
                    .Select(e => new ManualChoice(e.Original, e.Replacement!)).ToList(),
                BlockOverrides = c.BlockOverrides.Select(kv => new BlockOverrideData(kv.Key.X, kv.Key.Y, kv.Key.Z, kv.Value.ToString())).ToList(),
            };
        }
        return new ProjectInfo
        {
            SourcePath = s.SourcePath,
            SourceFormat = s.SourceFormat,
            DataVersion = s.DataVersion,
            VersionHint = s.VersionHint,
            Name = s.Name,
            Author = s.Author,
            ImportedOrigin = [_importedOrigin.X, _importedOrigin.Y, _importedOrigin.Z],
            ImportedWorldOrigin = _importedWorldOrigin is { } w ? [w.X, w.Y, w.Z] : null,
            Conversion = conversion,
            DisplayMode = DisplayModeIndex,
            Notes = _transformUndo.Count > 0 ? [$"{_transformUndo.Count} transformación(es) aplicada(s) sobre el original importado."] : [],
        };
    }

    [RelayCommand]
    private async Task OpenProjectAsync()
    {
        if (Dialogs is null) return;
        var path = await Dialogs.PickOpenFileAsync("Abrir proyecto de Schematic Studio (.ssproj)", ProjectFile.Extension);
        if (path is not null) await LoadProjectAsync(path);
    }

    /// <summary>Abre un proyecto: la construcción guardada y, si había conversión, la rehace con las mismas decisiones.</summary>
    public async Task LoadProjectAsync(string path, bool fromRecovery = false)
    {
        IsBusy = true;
        StatusText = $"Abriendo {Path.GetFileName(path)}…";
        var sw = Stopwatch.StartNew();
        Schematic model;
        ProjectInfo info;
        ProjectHistory history;
        ProjectContents contents;
        SchematicAnalysis analysis;
        try
        {
            (contents, analysis) = await Task.Run(() =>
            {
                var c = ProjectFile.LoadFull(path);
                return (c, SchematicAnalyzer.Analyze(c.Model));
            });
            (model, info, history) = (contents.Model, contents.Info, contents.History);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or NbtFormatException
                                       or System.Text.Json.JsonException or UnsupportedSchematicException or InvalidOperationException)
        {
            IsBusy = false;
            Log(LogLevel.Error, $"No se pudo abrir el proyecto {Path.GetFileName(path)}: {ex.Message}");
            if (Dialogs is not null) await Dialogs.ShowMessageAsync("Error al abrir el proyecto", ex.Message);
            return;
        }

        Apply(new ImportResult(model, analysis, [], NbtCompression.None, new FileInfo(path).Length, sw.Elapsed));
        IsBusy = false;
        if (info.ImportedOrigin is { Length: 3 } o) _importedOrigin = new Int3(o[0], o[1], o[2]);
        _importedWorldOrigin = info.ImportedWorldOrigin is { Length: 3 } w ? new Int3(w[0], w[1], w[2]) : null;
        foreach (var note in info.Notes) Log(LogLevel.Info, note);
        if (contents.TransformSteps.Count > 0)
        {
            foreach (var (m, d) in contents.TransformSteps) _transformUndo.Push((m, d));
            OnPropertyChanged(nameof(CanUndoTransform));
            Log(LogLevel.Info, $"Se pueden deshacer {contents.TransformSteps.Count} transformaciones guardadas en el proyecto.");
        }
        if (history.OperationCount > 0 && _editOriginal is { } edit)
        {
            edit.Restore(history.Undo, history.Redo);
            RefreshHistory();
            Log(LogLevel.Info, $"Historial recuperado: {history.Undo.Count} operaciones para deshacer y {history.Redo.Count} para rehacer.");
        }

        _projectPath = fromRecovery ? info.ProjectPath : path;
        SetFileInfo("Proyecto", fromRecovery ? "Recuperado (sin guardar)" : Path.GetFileName(path));
        if (!fromRecovery) AddRecent(path);
        Log(LogLevel.Info, $"Proyecto abierto: {path} (guardado el {info.SavedAtUtc.ToLocalTime():g}).");

        if (info.Conversion is { } c) await RestoreConversionAsync(c, info.DisplayMode, contents.EntityOverrides);
        IsDirty = fromRecovery;
        _changedSinceAutosave = false;
        UpdateTitle();
    }

    private async Task RestoreConversionAsync(ConversionState state, int displayMode, IReadOnlyDictionary<Int3, BlockEntityData?> entityOverrides)
    {
        await _databaseReady.Task;
        if (_db is null) { Log(LogLevel.Warning, "La base de datos de bloques no está disponible: no se puede rehacer la conversión del proyecto."); return; }
        var target = _db.Find(state.TargetVersion);
        if (target is null)
        {
            Log(LogLevel.Warning, $"La versión de destino del proyecto ({state.TargetVersion}) no está instalada: vuelve a convertir a otra versión.");
            return;
        }
        SourceVersion = _db.Find(state.SourceVersion) ?? SourceVersion;
        TargetVersion = target;
        MinSimilarity = Math.Round(state.MinSimilarity * 100);
        await ConvertAsync();
        if (_conversion is not { } conv) return;

        int restored = 0, skipped = 0;
        foreach (var m in state.ManualChoices)
        {
            var entry = conv.Entries.FirstOrDefault(e => e.Original == m.Original);
            if (entry is null || !conv.Target.Contains(m.Replacement)) { skipped++; continue; }
            entry.Replacement = m.Replacement;
            entry.Status = m.Replacement == entry.Original ? SubstitutionStatus.Kept : SubstitutionStatus.Manual;
            entry.Note = "Elegido manualmente";
            restored++;
        }
        foreach (var o in state.BlockOverrides)
        {
            if (!conv.Original.Contains(o.X, o.Y, o.Z)) { skipped++; continue; }
            var pos = new Int3(o.X, o.Y, o.Z);
            if (entityOverrides.TryGetValue(pos, out var entity)) conv.SetBlockOverride(pos, BlockState.Parse(o.State), entity);
            else conv.SetBlockOverride(pos, BlockState.Parse(o.State));
            restored++;
        }
        if (restored > 0) conv.Rebuild();
        AfterConversionChanged();
        DisplayModeIndex = Math.Clamp(displayMode, 0, 2);
        ResetEditorForDisplay();
        DisplayChanged?.Invoke();
        Log(LogLevel.Info, $"Conversión del proyecto rehecha: {state.ManualChoices.Count} elecciones manuales y {state.BlockOverrides.Count} bloques editados" +
                           (skipped > 0 ? $" ({skipped} no aplicables)." : "."));
    }

    /// <summary>Al cerrar: devuelve false si el usuario cancela.</summary>
    public async Task<bool> ConfirmCloseAsync()
    {
        if (!IsDirty || CurrentSchematic is null || Dialogs is null) return true;
        var choice = await Dialogs.ChooseAsync("Cambios sin guardar",
            "Hay cambios que no están guardados en un proyecto (.ssproj). El archivo original no se ha modificado. ¿Quieres guardarlos?",
            "Guardar proyecto", "No guardar", "Cancelar");
        if (choice == 0)
        {
            if (_projectPath is null)
            {
                await SaveProjectAsAsync();
                return !IsDirty;
            }
            return await SaveProjectToAsync(_projectPath);
        }
        return choice == 1;
    }

    // ------------------------------------------------------------------ recuperación

    /// <summary>Al arrancar: crea el marcador de esta sesión, activa el autoguardado y busca copias de sesiones que no se cerraron bien.</summary>
    public void StartRecoverySession()
    {
        try
        {
            Directory.CreateDirectory(RecoveryDirectory);
            File.WriteAllText(LockPath(Environment.ProcessId), DateTime.Now.ToString("O"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log(LogLevel.Warning, $"No se pudo preparar la recuperación automática: {ex.Message}");
            return;
        }
        CleanStaleLocks();
        HasRecovery = FindRecoverable().Count > 0;
        var seconds = int.TryParse(Environment.GetEnvironmentVariable("SCHEMATICSTUDIO_AUTOSAVE_SECONDS"), out var sec) && sec >= 5 ? sec : 120;
        _autosaveTimer = new Avalonia.Threading.DispatcherTimer(TimeSpan.FromSeconds(seconds), Avalonia.Threading.DispatcherPriority.Background, (_, _) => Autosave());
        _autosaveTimer.Start();
    }

    /// <summary>Borra marcadores de sesiones cerradas a la fuerza que no dejaron nada que recuperar.</summary>
    private static void CleanStaleLocks()
    {
        foreach (var lockFile in Directory.GetFiles(RecoveryDirectory, "session_*.lock"))
        {
            var idText = Path.GetFileNameWithoutExtension(lockFile)["session_".Length..];
            if (!int.TryParse(idText, out var pid) || pid == Environment.ProcessId || IsRunning(pid)) continue;
            if (File.Exists(AutosavePath(pid))) continue;
            try { File.Delete(lockFile); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Copias de recuperación de sesiones cuyo proceso ya no existe.</summary>
    public static List<string> FindRecoverable()
    {
        var result = new List<string>();
        if (!Directory.Exists(RecoveryDirectory)) return result;
        foreach (var file in Directory.GetFiles(RecoveryDirectory, "autosave_*" + ProjectFile.Extension))
        {
            var idText = Path.GetFileNameWithoutExtension(file)["autosave_".Length..];
            if (!int.TryParse(idText, out var pid) || pid == Environment.ProcessId) continue;
            if (IsRunning(pid)) continue;
            result.Add(file);
        }
        return result.OrderByDescending(File.GetLastWriteTimeUtc).ToList();
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited && p.ProcessName.Contains("SchematicStudio", StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>Guarda la copia de recuperación si hay cambios desde la última.</summary>
    public void Autosave()
    {
        if (!_changedSinceAutosave || CurrentSchematic is not { } s || IsBusy || IsConverting) return;
        try
        {
            var info = BuildProjectInfo() with { ProjectPath = _projectPath };
            ProjectFile.Save(AutosavePath(Environment.ProcessId), s, info, CurrentHistory(out _), _conversion?.EntityOverrides, TransformStepsToSave());
            _changedSinceAutosave = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log(LogLevel.Warning, $"No se pudo guardar la copia de recuperación: {ex.Message}");
        }
    }

    /// <summary>Cierre normal: se borran el marcador y la copia de esta sesión.</summary>
    public void EndRecoverySession()
    {
        _autosaveTimer?.Stop();
        foreach (var f in new[] { LockPath(Environment.ProcessId), AutosavePath(Environment.ProcessId), AutosavePath(Environment.ProcessId) + ".bak" })
        {
            try { if (File.Exists(f)) File.Delete(f); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    [RelayCommand]
    public async Task RecoverAsync()
    {
        var files = FindRecoverable();
        if (files.Count == 0)
        {
            HasRecovery = false;
            if (Dialogs is not null) await Dialogs.ShowMessageAsync("Recuperar trabajo", "No hay trabajo pendiente de recuperar.");
            return;
        }
        if (Dialogs is null) return;
        var newest = files[0];
        var choice = await Dialogs.ChooseAsync("Recuperar trabajo",
            $"Schematic Studio no se cerró correctamente y hay trabajo sin guardar del {File.GetLastWriteTime(newest):g}. ¿Quieres recuperarlo?" +
            (files.Count > 1 ? $"\n\n(Hay {files.Count} copias; se abrirá la más reciente.)" : ""),
            "Recuperar", "Descartar", "Más tarde");
        if (choice == 0)
        {
            await LoadProjectAsync(newest, fromRecovery: true);
            Log(LogLevel.Info, "Trabajo recuperado. Guárdalo como proyecto (Ctrl+S) para conservarlo.");
            DeleteRecoveryFiles(newest);
        }
        else if (choice == 1)
        {
            foreach (var f in files) DeleteRecoveryFiles(f);
            Log(LogLevel.Info, "Copias de recuperación descartadas.");
        }
        HasRecovery = FindRecoverable().Count > 0;
    }

    private static void DeleteRecoveryFiles(string autosave)
    {
        var pid = Path.GetFileNameWithoutExtension(autosave)["autosave_".Length..];
        foreach (var f in new[] { autosave, autosave + ".bak", Path.Combine(RecoveryDirectory, $"session_{pid}.lock") })
        {
            try { if (File.Exists(f)) File.Delete(f); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    // ------------------------------------------------------------------ validación

    [RelayCommand]
    private async Task ValidateFileAsync()
    {
        if (Dialogs is null) return;
        var path = await Dialogs.PickSchematicFileAsync();
        if (path is null || path.EndsWith(ProjectFile.Extension, StringComparison.OrdinalIgnoreCase)) return;
        if (!_databaseReady.Task.IsCompleted) StatusText = "Esperando a la base de datos de bloques…";
        await _databaseReady.Task;
        IsBusy = true;
        StatusText = $"Validando {Path.GetFileName(path)}…";
        try
        {
            var db = _db;
            var report = await Task.Run(() => FormatConverter.SchematicValidator.Validate(path, db));
            foreach (var e in report.Errors) Log(LogLevel.Error, $"Validación de {Path.GetFileName(path)}: {e}");
            foreach (var w in report.Warnings) Log(LogLevel.Warning, $"Validación de {Path.GetFileName(path)}: {w}");
            Log(LogLevel.Info, $"Validación de {Path.GetFileName(path)}: {report.Summary}");
            StatusText = $"{Path.GetFileName(path)}: {report.Summary}";
            static string List(string title, List<string> items) => items.Count == 0 ? "" : $"\n\n{title}:\n• " + string.Join("\n• ", items.Take(30)) + (items.Count > 30 ? $"\n… y {items.Count - 30} más (ver registro)" : "");
            await Dialogs.ShowMessageAsync($"Validación — {Path.GetFileName(path)}",
                $"{report.Format} · {report.Version}\n\n{report.Summary}" +
                List("Errores", report.Errors) + List("Avisos", report.Warnings) + List("Información", report.Info));
        }
        finally { IsBusy = false; }
    }
}