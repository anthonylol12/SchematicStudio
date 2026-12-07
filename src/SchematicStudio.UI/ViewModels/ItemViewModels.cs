using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using SchematicStudio.Core.Analysis;
using SchematicStudio.Core.Model;
using SchematicStudio.Renderer3D.Appearance;

namespace SchematicStudio.UI.ViewModels;

public enum LogLevel { Info, Warning, Error }

public sealed record LogEntry(DateTime Time, LogLevel Level, string Message)
{
    public string TimeText => Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    public string LevelText => Level switch { LogLevel.Warning => "AVISO", LogLevel.Error => "ERROR", _ => "INFO" };

    /// <summary>Texto que leen los lectores de pantalla y que se copia (antes era «LogEntry { Time = … }»).</summary>
    public override string ToString() => $"{TimeText} {LevelText}: {Message}";
    public IBrush LevelBrush => Level switch
    {
        LogLevel.Warning => new SolidColorBrush(Color.FromRgb(0xE8, 0xB3, 0x41)),
        LogLevel.Error => new SolidColorBrush(Color.FromRgb(0xF0, 0x60, 0x5A)),
        _ => new SolidColorBrush(Color.FromRgb(0x7E, 0xA8, 0xE0)),
    };
}

public sealed record KeyValueRow(string Key, string Value);

public sealed record RecentFileItem(string Path)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public bool Exists => File.Exists(Path);
}

public sealed record ExplorerItem(string Path, long Size)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Extension => System.IO.Path.GetExtension(Path).ToLowerInvariant();
    public string SizeText => Formatting.FileSize(Size);
}

public sealed record StateCountRow(string State, long Count);

/// <summary>Material (tipo de bloque) presente en la construcción.</summary>
public sealed partial class MaterialItemViewModel : ObservableObject
{
    private readonly Action _visibilityChanged;

    public MaterialItemViewModel(BlockTypeCount type, BlockState sampleState, Action visibilityChanged)
    {
        Id = type.Name;
        DisplayName = Formatting.PrettyName(type.Name);
        Count = type.Count;
        Percent = type.Percent;
        PaletteIndices = type.PaletteIndices;
        var a = BlockAppearanceProvider.Get(sampleState);
        Swatch = new SolidColorBrush(Color.FromRgb((byte)(a.R * 255), (byte)(a.G * 255), (byte)(a.B * 255)));
        _visibilityChanged = visibilityChanged;
    }

    public string Id { get; }
    public string DisplayName { get; }
    public long Count { get; }
    public double Percent { get; }
    public string CountText => Count.ToString("N0", CultureInfo.CurrentCulture);
    public string PercentText => Percent.ToString("0.0", CultureInfo.CurrentCulture) + " %";
    public IReadOnlyList<int> PaletteIndices { get; }
    public IBrush Swatch { get; }

    [ObservableProperty]
    private bool _isVisible = true;

    partial void OnIsVisibleChanged(bool value) => _visibilityChanged();
}

/// <summary>Información del bloque seleccionado en el visor.</summary>
public sealed class BlockInfoViewModel
{
    public BlockInfoViewModel(Schematic s, Int3 pos, string? availability = null, string? texture = null, string? alternative = null)
    {
        Availability = availability ?? "Cargando base de datos…";
        Texture = texture ?? "Cargando base de datos…";
        Alternative = alternative ?? "Convierte a otra versión para ver la alternativa";
        var state = s.GetBlock(pos.X, pos.Y, pos.Z);
        var a = BlockAppearanceProvider.Get(state);
        Name = Formatting.PrettyName(state.Name);
        Id = state.Name;
        FullState = state.ToString();
        Position = pos;
        Coordinates = $"X {pos.X}  ·  Y {pos.Y}  ·  Z {pos.Z}";
        // Respecto al origen de pegado; en el mundo si se conoce la posición del origen.
        var world = pos - s.Origin + (s.WorldOrigin ?? Int3.Zero);
        OffsetCoordinates = $"X {world.X}  ·  Y {world.Y}  ·  Z {world.Z}";
        Properties = state.Properties.Select(p => new KeyValueRow(p.Key, p.Value)).ToList();
        Swatch = new SolidColorBrush(Color.FromRgb((byte)(a.R * 255), (byte)(a.G * 255), (byte)(a.B * 255)));
        // Aire o structure_void (p. ej. tras borrar el bloque seleccionado): antes se describía como «forma Full · opaco».
        MaterialText = state.IsEmpty || a.Kind == RenderKind.Invisible
            ? "Vacío · no se dibuja"
            : $"#{(byte)(a.R * 255):X2}{(byte)(a.G * 255):X2}{(byte)(a.B * 255):X2} · forma {a.Shape} · {(a.Kind == RenderKind.Transparent ? "translúcido" : "opaco")}";
        BlockEntity = s.GetBlockEntity(pos)?.Id;
    }

    /// <summary>Posición del bloque en la construcción (para refrescar el panel si se edita).</summary>
    public Int3 Position { get; }
    public string Availability { get; }
    public string Texture { get; }
    public string Alternative { get; }
    public string Name { get; }
    public string Id { get; }
    public string FullState { get; }
    public string Coordinates { get; }
    public string OffsetCoordinates { get; }
    public IReadOnlyList<KeyValueRow> Properties { get; }
    public bool HasProperties => Properties.Count > 0;
    public IBrush Swatch { get; }
    public string MaterialText { get; }
    public string? BlockEntity { get; }
    public bool HasBlockEntity => BlockEntity is not null;
}

public static class Formatting
{
    public static string PrettyName(string id)
    {
        var path = id.Contains(':') ? id[(id.IndexOf(':') + 1)..] : id;
        var words = path.Split('_', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.ToUpperInvariant(w[0]) + w[1..]);
        return string.Join(' ', words);
    }

    public static string FileSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024):0.##} MB",
    };
}
