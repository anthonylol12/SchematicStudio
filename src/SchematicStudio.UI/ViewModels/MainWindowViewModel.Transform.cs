using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SchematicStudio.Core.Analysis;
using SchematicStudio.Core.Model;
using SchematicStudio.TransformEngine;

namespace SchematicStudio.UI.ViewModels;

/// <summary>
/// Transformaciones: origen (punto de pegado), posición en el mundo, mover, rotar, reflejar, centrar, ajustar al suelo
/// y recortar. Los cambios de origen solo modifican metadatos (no se regeneran mallas). Las transformaciones geométricas
/// crean una construcción nueva; la original importada nunca se modifica en disco y se pueden deshacer.
/// </summary>
public sealed partial class MainWindowViewModel
{
    private readonly Stack<(Schematic Schematic, string Description)> _transformUndo = new();
    private Int3 _importedOrigin;
    private Int3? _importedWorldOrigin;
    private bool _syncingTransformFields;

    /// <summary>El visor debe redibujar el marcador de origen.</summary>
    public event Action<Int3>? OriginMarkerChanged;

    [ObservableProperty] private int _originX;
    [ObservableProperty] private int _originY;
    [ObservableProperty] private int _originZ;
    [ObservableProperty] private int _worldX;
    [ObservableProperty] private int _worldY;
    [ObservableProperty] private int _worldZ;
    [ObservableProperty] private bool _hasWorldPosition;
    [ObservableProperty] private int _nudgeStep = 1;
    [ObservableProperty] private string _transformInfo = "";

    public bool CanUndoTransform => _transformUndo.Count > 0;

    /// <summary>Se llama al importar un archivo: guarda la posición importada y vacía el historial de transformaciones.</summary>
    private void OnImportedForTransform(Schematic s)
    {
        _transformUndo.Clear();
        _importedOrigin = s.Origin;
        _importedWorldOrigin = s.WorldOrigin;
        SyncTransformFields();
        OnPropertyChanged(nameof(CanUndoTransform));
    }

    private void SyncTransformFields()
    {
        _syncingTransformFields = true;
        try
        {
            var s = CurrentSchematic;
            OriginX = s?.Origin.X ?? 0;
            OriginY = s?.Origin.Y ?? 0;
            OriginZ = s?.Origin.Z ?? 0;
            HasWorldPosition = s?.WorldOrigin is not null;
            var w = s?.WorldOrigin ?? Int3.Zero;
            WorldX = w.X; WorldY = w.Y; WorldZ = w.Z;
            TransformInfo = s is null ? "" :
                $"Tamaño {s.Width} × {s.Height} × {s.Length}. El origen es el bloque que WorldEdit coloca en tu posición al pegar " +
                "(eje X rojo, Y verde, Z azul; bloque magenta en el visor).";
        }
        finally { _syncingTransformFields = false; }
    }

    partial void OnOriginXChanged(int value) => OriginFieldEdited();
    partial void OnOriginYChanged(int value) => OriginFieldEdited();
    partial void OnOriginZChanged(int value) => OriginFieldEdited();
    partial void OnWorldXChanged(int value) => WorldFieldEdited();
    partial void OnWorldYChanged(int value) => WorldFieldEdited();
    partial void OnWorldZChanged(int value) => WorldFieldEdited();

    private void OriginFieldEdited()
    {
        if (_syncingTransformFields || CurrentSchematic is null) return;
        SetOrigin(new Int3(OriginX, OriginY, OriginZ), log: null);
    }

    private void WorldFieldEdited()
    {
        if (_syncingTransformFields || CurrentSchematic is not { } s) return;
        SetWorldOrigin(new Int3(WorldX, WorldY, WorldZ));
    }

    partial void OnHasWorldPositionChanged(bool value)
    {
        if (_syncingTransformFields || CurrentSchematic is null) return;
        SetWorldOrigin(value ? new Int3(WorldX, WorldY, WorldZ) : null);
        Log(LogLevel.Info, value ? "Posición en el mundo activada: se guardará al exportar." : "Posición en el mundo eliminada: no se guardará al exportar.");
    }

    // ------------------------------------------------------------------ origen y posición

    /// <summary>Cambia el origen (relativo a la esquina mínima) en el original y en la conversión, sin regenerar mallas.</summary>
    private void SetOrigin(Int3 origin, string? log)
    {
        if (CurrentSchematic is not { } s) return;
        s.Origin = origin;
        if (_conversion?.Converted is { } c) c.Origin = origin;
        AfterOriginChanged();
        if (log is not null) Log(LogLevel.Info, log);
    }

    private void SetWorldOrigin(Int3? world)
    {
        if (CurrentSchematic is not { } s) return;
        s.WorldOrigin = world;
        if (_conversion?.Converted is { } c) c.WorldOrigin = world;
        AfterOriginChanged();
    }

    private void AfterOriginChanged()
    {
        if (CurrentSchematic is not { } s) return;
        SyncTransformFields();
        SetFileInfo("Origen (pegado)", s.Origin.ToString());
        SetFileInfo("Posición en el mundo", s.WorldOrigin?.ToString() ?? "No guardada");
        OriginMarkerChanged?.Invoke(s.Origin);
        MarkDirty();
        if (SelectedBlock is not null && _selection?.Primary is { } p) OnBlockSelected(p);
        StatusText = $"Origen {s.Origin} · posición en el mundo {s.WorldOrigin?.ToString() ?? "no guardada"}";
    }

    private void SetFileInfo(string key, string value)
    {
        var row = FileInfo.FirstOrDefault(r => r.Key == key);
        if (row is null) FileInfo.Add(new KeyValueRow(key, value));
        else FileInfo[FileInfo.IndexOf(row)] = row with { Value = value };
    }

    /// <summary>Mueve el modelo respecto al origen («X+», «Y-»...): el origen se desplaza en sentido contrario.</summary>
    [RelayCommand]
    private void MoveModel(string? direction)
    {
        if (CurrentSchematic is not { } s || direction is not { Length: 2 }) return;
        int step = Math.Max(1, NudgeStep) * (direction[1] == '-' ? -1 : 1);
        var delta = direction[0] switch { 'X' => new Int3(step, 0, 0), 'Y' => new Int3(0, step, 0), _ => new Int3(0, 0, step) };
        SetOrigin(s.Origin - delta, $"Modelo movido {direction} {Math.Abs(step)} respecto al origen: origen {s.Origin - delta}.");
    }

    [RelayCommand]
    private void CenterOrigin()
    {
        if (CurrentSchematic is not { } s) return;
        var c = SchematicTransform.BottomCenter(s);
        SetOrigin(c, $"Origen centrado en la base: {c}.");
    }

    [RelayCommand]
    private void SnapToGround()
    {
        if (CurrentSchematic is not { } s) return;
        int y = SchematicTransform.LowestBlockY(s);
        SetOrigin(new Int3(s.Origin.X, y, s.Origin.Z), $"Ajustado al suelo: el bloque más bajo (Y {y}) queda a la altura del punto de pegado.");
    }

    [RelayCommand]
    private void OriginAtSelection()
    {
        if (CurrentSchematic is null) return;
        if (_selection?.Primary is not { } p)
        {
            StatusText = "Haz clic en un bloque para usarlo como origen.";
            return;
        }
        SetOrigin(p, $"Origen en el bloque seleccionado {p}.");
    }

    [RelayCommand]
    private void ResetPosition()
    {
        if (CurrentSchematic is null) return;
        if (_transformUndo.Count > 0)
        {
            // Vuelve a la geometría importada y a su posición.
            var first = _transformUndo.Last();
            _transformUndo.Clear();
            ReplaceSchematic(first.Schematic, "Restablecida la construcción importada (sin rotaciones, reflejos ni recortes).");
        }
        SetOrigin(_importedOrigin, null);
        SetWorldOrigin(_importedWorldOrigin);
        Log(LogLevel.Info, $"Posición restablecida a la importada: origen {_importedOrigin}, mundo {_importedWorldOrigin?.ToString() ?? "no guardada"}.");
    }

    // ------------------------------------------------------------------ transformaciones geométricas

    [RelayCommand]
    private Task RotateAsync(string? turns) =>
        TransformAsync(s => SchematicTransform.Rotate(s, int.Parse(turns ?? "1", CultureInfo.InvariantCulture)),
            turns switch { "-1" => "Rotado 90° antihorario", "2" => "Rotado 180°", _ => "Rotado 90° horario" });

    [RelayCommand]
    private Task MirrorAsync(string? axis) =>
        TransformAsync(s => SchematicTransform.Mirror(s, axis == "Z" ? MirrorAxis.Z : MirrorAxis.X),
            axis == "Z" ? "Reflejado norte ↔ sur (eje Z)" : "Reflejado este ↔ oeste (eje X)");

    [RelayCommand]
    private Task CropAsync() => TransformAsync(SchematicTransform.Crop, "Recortado el espacio vacío");

    [RelayCommand]
    private void UndoTransform()
    {
        if (_transformUndo.Count == 0) return;
        var (previous, description) = _transformUndo.Pop();
        ReplaceSchematic(previous, $"Deshecho: {description}.");
    }

    private async Task TransformAsync(Func<Schematic, Schematic> transform, string description)
    {
        if (CurrentSchematic is not { } s || IsBusy) return;
        IsBusy = true;
        StatusText = description + "…";
        try
        {
            var result = await Task.Run(() => transform(s));
            if (result.Width == s.Width && result.Height == s.Height && result.Length == s.Length && description.StartsWith("Recortado"))
            {
                Log(LogLevel.Info, "No hay espacio vacío que recortar.");
                return;
            }
            _transformUndo.Push((s, description));
            ReplaceSchematic(result, $"{description}: {s.Width}×{s.Height}×{s.Length} → {result.Width}×{result.Height}×{result.Length}, origen {result.Origin}.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            Log(LogLevel.Error, $"{description}: {ex.Message}");
        }
        finally { IsBusy = false; }
    }

    /// <summary>Sustituye la construcción en memoria tras una transformación (descarta conversión y deshacer de edición).</summary>
    private void ReplaceSchematic(Schematic s, string log)
    {
        bool hadConversion = _conversion is not null;
        bool hadEdits = _editOriginal?.CanUndo == true;
        var analysis = SchematicAnalyzer.Analyze(s);
        CurrentSchematic = s;
        Analysis = analysis;
        SelectedBlock = null;
        SelectedMaterial = null;
        SetFileInfo("Dimensiones", $"{s.Width} × {s.Height} × {s.Length}");
        var row = Statistics.FirstOrDefault(r => r.Key == "Dimensiones (X × Y × Z)");
        if (row is not null) Statistics[Statistics.IndexOf(row)] = row with { Value = $"{s.Width} × {s.Height} × {s.Length}" };
        ApplyMaterials(analysis, s);
        SchematicChanged?.Invoke(s);
        AfterOriginChanged();
        OnPropertyChanged(nameof(CanUndoTransform));
        Log(LogLevel.Info, log);
        if (hadConversion) Log(LogLevel.Warning, "La conversión se ha descartado porque la construcción ha cambiado. Pulsa «Convertir» de nuevo (tus reglas guardadas se aplican solas).");
        if (hadEdits) Log(LogLevel.Info, "El historial de ediciones de bloques se ha reiniciado; usa «Deshacer transformación» para volver atrás.");
        StatusText = log;
    }
}
