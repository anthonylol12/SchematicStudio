using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using SchematicStudio.Core.Model;
using SchematicStudio.Core.Nbt;
using SchematicStudio.SchematicReader;
using SchematicStudio.SchematicWriter;

namespace SchematicStudio.ProjectManager;

/// <summary>Elección manual de sustituto para un tipo de bloque.</summary>
public sealed record ManualChoice(string Original, string Replacement);

/// <summary>Bloque editado a mano sobre la construcción convertida.</summary>
public sealed record BlockOverrideData(int X, int Y, int Z, string State);

/// <summary>Estado de la conversión de versión guardado en el proyecto (se reconstruye al abrir).</summary>
public sealed record ConversionState
{
    public required string SourceVersion { get; init; }
    public required string TargetVersion { get; init; }
    public double MinSimilarity { get; init; } = 0.6;
    public List<ManualChoice> ManualChoices { get; init; } = new();
    public List<BlockOverrideData> BlockOverrides { get; init; } = new();
}

/// <summary>Metadatos de un proyecto (project.json dentro del .ssproj).</summary>
public sealed record ProjectInfo
{
    public const int CurrentFormatVersion = 1;

    public int FormatVersion { get; init; } = CurrentFormatVersion;
    public string AppVersion { get; init; } = "Schematic Studio 0.7";
    public DateTime SavedAtUtc { get; init; } = DateTime.UtcNow;
    /// <summary>Archivo del que se importó la construcción (solo informativo; no se vuelve a leer).</summary>
    public string? SourcePath { get; init; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public SchematicFormat SourceFormat { get; init; }
    public int DataVersion { get; init; }
    public string? VersionHint { get; init; }
    public string? Name { get; init; }
    public string? Author { get; init; }
    /// <summary>Origen y posición en el mundo tal como se importaron (para «Restablecer posición»).</summary>
    public int[]? ImportedOrigin { get; init; }
    public int[]? ImportedWorldOrigin { get; init; }
    public ConversionState? Conversion { get; init; }
    /// <summary>0 = original, 1 = convertido, 2 = comparación.</summary>
    public int DisplayMode { get; init; }
    public List<string> Notes { get; init; } = new();
    /// <summary>Solo en copias de recuperación: proyecto .ssproj al que pertenecía el trabajo (si se había guardado).</summary>
    public string? ProjectPath { get; init; }
}

/// <summary>
/// Proyecto de Schematic Studio (.ssproj): un ZIP con <c>project.json</c> (metadatos y decisiones de conversión)
/// y <c>model.schem</c> (la construcción actual, con ediciones y transformaciones, en Sponge v3 sin pérdidas:
/// mismos estados, entidades de bloque, entidades, origen y posición en el mundo).
/// El guardado es atómico (archivo temporal + reemplazo) y conserva la versión anterior como .bak.
/// </summary>
public static class ProjectFile
{
    public const string Extension = ".ssproj";
    private const string InfoEntry = "project.json";
    private const string ModelEntry = "model.schem";
    private const string HistoryEntry = "history.nbt";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static void Save(string path, Schematic model, ProjectInfo info, ProjectHistory? history = null)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var tmp = full + ".tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                var infoEntry = zip.CreateEntry(InfoEntry, CompressionLevel.Optimal);
                using (var s = infoEntry.Open()) JsonSerializer.Serialize(s, info with { SavedAtUtc = DateTime.UtcNow }, Json);

                // El .schem ya va comprimido con GZip: se guarda sin volver a comprimir.
                var modelEntry = zip.CreateEntry(ModelEntry, CompressionLevel.NoCompression);
                using var ms = modelEntry.Open();
                var doc = SpongeSchematicWriter.Write(new WriterInput
                {
                    Schematic = model,
                    Palette = model.Palette.ToArray(),
                    DataVersion = model.DataVersion,
                    Name = model.Name,
                    Author = model.Author,
                }, 3);
                NbtSerializer.Write(ms, doc);
                ms.Dispose();
                if (history is { OperationCount: > 0 })
                {
                    var historyEntry = zip.CreateEntry(HistoryEntry, CompressionLevel.NoCompression);
                    using var hs = historyEntry.Open();
                    NbtSerializer.Write(hs, new NbtDocument("History", history.ToNbt()));
                }
            }
            if (File.Exists(full)) File.Copy(full, full + ".bak", overwrite: true);
            File.Move(tmp, full, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    public static (Schematic Model, ProjectInfo Info) Load(string path) { var (m, i, _) = LoadWithHistory(path); return (m, i); }

    /// <summary>Abre el proyecto con su historial de deshacer/rehacer (vacío en proyectos sin historial).</summary>
    public static (Schematic Model, ProjectInfo Info, ProjectHistory History) LoadWithHistory(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var infoEntry = zip.GetEntry(InfoEntry) ?? throw new InvalidDataException("El proyecto no contiene project.json.");
        ProjectInfo info;
        using (var s = infoEntry.Open())
            info = JsonSerializer.Deserialize<ProjectInfo>(s, Json) ?? throw new InvalidDataException("project.json vacío.");
        if (info.FormatVersion > ProjectInfo.CurrentFormatVersion)
            throw new InvalidDataException($"El proyecto se creó con una versión más reciente de Schematic Studio (formato {info.FormatVersion}).");

        var modelEntry = zip.GetEntry(ModelEntry) ?? throw new InvalidDataException("El proyecto no contiene model.schem.");
        using var ms = new MemoryStream();
        using (var s = modelEntry.Open()) s.CopyTo(ms);
        ms.Position = 0;
        var doc = NbtSerializer.Read(ms);
        var reader = new SchematicImporter().DetectReader(doc) ?? throw new InvalidDataException("model.schem no es un schematic válido.");
        var model = reader.Read(doc, new ImportContext(CancellationToken.None, null));

        model.DataVersion = info.DataVersion;
        model.VersionHint = info.VersionHint;
        model.SourceFormat = info.SourceFormat;
        model.SourcePath = info.SourcePath;
        model.Name = info.Name;
        model.Author = info.Author;

        var history = ProjectHistory.Empty;
        if (zip.GetEntry(HistoryEntry) is { } h)
        {
            using var hms = new MemoryStream();
            using (var s = h.Open()) s.CopyTo(hms);
            hms.Position = 0;
            history = ProjectHistory.FromNbt(NbtSerializer.Read(hms).Root);
        }
        return (model, info, history);
    }
}
