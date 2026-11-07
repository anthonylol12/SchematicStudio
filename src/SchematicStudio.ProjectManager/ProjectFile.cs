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
    public string AppVersion { get; init; } = "Schematic Studio 0.8";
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
    /// <summary>Transformaciones que se pueden deshacer (rotar, recortar…), de la más antigua a la más reciente.</summary>
    public List<string> TransformSteps { get; init; } = new();
}

/// <summary>Contenido completo de un proyecto abierto.</summary>
public sealed record ProjectContents(
    Schematic Model,
    ProjectInfo Info,
    ProjectHistory History,
    IReadOnlyDictionary<Int3, BlockEntityData?> EntityOverrides,
    IReadOnlyList<(Schematic Model, string Description)> TransformSteps);

/// <summary>
/// Proyecto de Schematic Studio (.ssproj): un ZIP con <c>project.json</c> (metadatos y decisiones de conversión),
/// <c>model.schem</c> (la construcción actual, con ediciones y transformaciones, en Sponge v3 sin pérdidas: mismos
/// estados, entidades de bloque, entidades, origen y posición en el mundo) y, si los hay, <c>history.nbt</c> (deshacer y
/// rehacer), <c>conversion_entities.nbt</c> (cofres y carteles corregidos en la vista convertida) y
/// <c>transforms/N.schem</c> (la construcción antes de cada transformación, para deshacerlas).
/// El guardado es atómico (archivo temporal + reemplazo) y conserva la versión anterior como .bak.
/// </summary>
public static class ProjectFile
{
    public const string Extension = ".ssproj";
    /// <summary>Número máximo de transformaciones deshacibles que se guardan (cada una es una copia de la construcción).</summary>
    public const int MaxSavedTransforms = 5;
    private const string InfoEntry = "project.json";
    private const string ModelEntry = "model.schem";
    private const string HistoryEntry = "history.nbt";
    private const string EntitiesEntry = "conversion_entities.nbt";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static void Save(string path, Schematic model, ProjectInfo info, ProjectHistory? history = null,
        IReadOnlyDictionary<Int3, BlockEntityData?>? entityOverrides = null, IReadOnlyList<(Schematic Model, string Description)>? transformSteps = null)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var tmp = full + ".tmp";
        var steps = transformSteps?.TakeLast(MaxSavedTransforms).ToList() ?? [];
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                var infoEntry = zip.CreateEntry(InfoEntry, CompressionLevel.Optimal);
                using (var s = infoEntry.Open())
                    JsonSerializer.Serialize(s, info with { SavedAtUtc = DateTime.UtcNow, TransformSteps = steps.Select(t => t.Description).ToList() }, Json);

                WriteModel(zip, ModelEntry, model);
                for (int i = 0; i < steps.Count; i++) WriteModel(zip, $"transforms/{i}.schem", steps[i].Model);

                if (history is { OperationCount: > 0 })
                {
                    using var hs = zip.CreateEntry(HistoryEntry, CompressionLevel.NoCompression).Open();
                    NbtSerializer.Write(hs, new NbtDocument("History", history.ToNbt()));
                }
                if (entityOverrides is { Count: > 0 })
                {
                    var list = new NbtList(NbtTagType.Compound);
                    foreach (var (p, e) in entityOverrides)
                    {
                        var c = new NbtCompound { ["Pos"] = new NbtIntArray([p.X, p.Y, p.Z]) };
                        if (e is not null) { c["Id"] = new NbtString(e.Id); c["Data"] = e.Data; }
                        list.Add(c);
                    }
                    using var es = zip.CreateEntry(EntitiesEntry, CompressionLevel.NoCompression).Open();
                    NbtSerializer.Write(es, new NbtDocument("Entities", new NbtCompound { ["Entities"] = list }));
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

    // El .schem ya va comprimido con GZip: se guarda sin volver a comprimir.
    private static void WriteModel(ZipArchive zip, string entry, Schematic model)
    {
        using var ms = zip.CreateEntry(entry, CompressionLevel.NoCompression).Open();
        var doc = SpongeSchematicWriter.Write(new WriterInput
        {
            Schematic = model,
            Palette = model.Palette.ToArray(),
            DataVersion = model.DataVersion,
            Name = model.Name,
            Author = model.Author,
        }, 3);
        NbtSerializer.Write(ms, doc);
    }

    public static (Schematic Model, ProjectInfo Info) Load(string path) { var c = LoadFull(path); return (c.Model, c.Info); }

    /// <summary>Abre el proyecto con su historial de deshacer/rehacer (vacío en proyectos sin historial).</summary>
    public static (Schematic Model, ProjectInfo Info, ProjectHistory History) LoadWithHistory(string path)
    {
        var c = LoadFull(path);
        return (c.Model, c.Info, c.History);
    }

    public static ProjectContents LoadFull(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var infoEntry = zip.GetEntry(InfoEntry) ?? throw new InvalidDataException("El proyecto no contiene project.json.");
        ProjectInfo info;
        using (var s = infoEntry.Open())
            info = JsonSerializer.Deserialize<ProjectInfo>(s, Json) ?? throw new InvalidDataException("project.json vacío.");
        if (info.FormatVersion > ProjectInfo.CurrentFormatVersion)
            throw new InvalidDataException($"El proyecto se creó con una versión más reciente de Schematic Studio (formato {info.FormatVersion}).");

        var model = ReadModel(zip, ModelEntry, info) ?? throw new InvalidDataException("El proyecto no contiene model.schem.");

        var history = ProjectHistory.Empty;
        if (ReadNbt(zip, HistoryEntry) is { } h) history = ProjectHistory.FromNbt(h);

        var overrides = new Dictionary<Int3, BlockEntityData?>();
        if (ReadNbt(zip, EntitiesEntry) is { } en && en.TryGet<NbtList>("Entities", out var list))
            foreach (var c in list.OfType<NbtCompound>())
            {
                if (!c.TryGet<NbtIntArray>("Pos", out var pos) || pos.Value.Length < 3) continue;
                var p = new Int3(pos.Value[0], pos.Value[1], pos.Value[2]);
                overrides[p] = c.TryGetString("Id") is { } id && c.TryGet<NbtCompound>("Data", out var data) ? new BlockEntityData(p, id, data) : null;
            }

        var steps = new List<(Schematic, string)>();
        for (int i = 0; i < info.TransformSteps.Count; i++)
            if (ReadModel(zip, $"transforms/{i}.schem", info) is { } m) steps.Add((m, info.TransformSteps[i]));

        return new ProjectContents(model, info, history, overrides, steps);
    }

    private static NbtCompound? ReadNbt(ZipArchive zip, string entry)
    {
        if (zip.GetEntry(entry) is not { } e) return null;
        using var ms = new MemoryStream();
        using (var s = e.Open()) s.CopyTo(ms);
        ms.Position = 0;
        return NbtSerializer.Read(ms).Root;
    }

    private static Schematic? ReadModel(ZipArchive zip, string entry, ProjectInfo info)
    {
        if (zip.GetEntry(entry) is not { } e) return null;
        using var ms = new MemoryStream();
        using (var s = e.Open()) s.CopyTo(ms);
        ms.Position = 0;
        var doc = NbtSerializer.Read(ms);
        var reader = new SchematicImporter().DetectReader(doc) ?? throw new InvalidDataException($"{entry} no es un schematic válido.");
        var model = reader.Read(doc, new ImportContext(CancellationToken.None, null));
        model.DataVersion = info.DataVersion;
        model.VersionHint = info.VersionHint;
        model.SourceFormat = info.SourceFormat;
        model.SourcePath = info.SourcePath;
        model.Name = info.Name;
        model.Author = info.Author;
        return model;
    }
}
