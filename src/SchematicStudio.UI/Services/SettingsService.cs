using System.Text.Json;

namespace SchematicStudio.UI.Services;

/// <summary>Configuración de usuario persistida en JSON (%APPDATA%\SchematicStudio\settings.json).</summary>
public sealed class AppSettings
{
    public List<string> RecentFiles { get; set; } = new();
    public string? ExplorerFolder { get; set; }
    public bool ShowGrid { get; set; } = true;
    public bool ShowAxes { get; set; } = true;
    public bool ShowBounds { get; set; } = true;
    public bool ShowTextures { get; set; } = true;
    public double LeftPanelWidth { get; set; } = 340;
    public double RightPanelWidth { get; set; } = 310;
    public double BottomPanelHeight { get; set; } = 200;
}

public static class SettingsService
{
    public const int MaxRecentFiles = 15;

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static string SettingsDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SchematicStudio");

    public static string SettingsPath => Path.Combine(SettingsDirectory, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath), Options) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Configuración corrupta o inaccesible: se usan los valores por defecto.
        }
        return new AppSettings();
    }

    /// <summary>Guardado seguro: escribe a un archivo temporal y lo reemplaza de forma atómica.</summary>
    public static void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            var tmp = SettingsPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Options));
            File.Move(tmp, SettingsPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // No es crítico: se perderán los recientes de esta sesión.
        }
    }
}
