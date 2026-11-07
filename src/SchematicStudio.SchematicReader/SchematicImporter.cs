using System.Diagnostics;
using SchematicStudio.Core.Analysis;
using SchematicStudio.Core.Model;
using SchematicStudio.Core.Nbt;
using SchematicStudio.SchematicReader.Formats;

namespace SchematicStudio.SchematicReader;

public sealed record ImportResult(
    Schematic Schematic,
    SchematicAnalysis Analysis,
    IReadOnlyList<string> Warnings,
    NbtCompression Compression,
    long FileSize,
    TimeSpan Duration);

/// <summary>
/// Punto de entrada de la importación: abre el archivo en solo lectura, detecta el formato por
/// su contenido (no por la extensión), lo convierte al modelo interno y lo analiza.
/// El archivo original nunca se modifica.
/// </summary>
public sealed class SchematicImporter
{
    /// <summary>Tamaño máximo de archivo comprimido aceptado (1 GiB).</summary>
    public const long MaxFileSize = 1L << 30;

    private readonly IReadOnlyList<ISchematicFormatReader> _readers;

    public SchematicImporter()
        : this([new LitematicaReader(), new StructureNbtReader(), new SpongeSchematicReader(), new McEditSchematicReader()])
    {
    }

    public SchematicImporter(IReadOnlyList<ISchematicFormatReader> readers) => _readers = readers;

    public static IReadOnlyList<string> SupportedExtensions { get; } = [".schem", ".schematic", ".litematic", ".nbt"];

    public static bool IsSupportedExtension(string path) =>
        SupportedExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

    public ISchematicFormatReader? DetectReader(NbtDocument document) => _readers.FirstOrDefault(r => r.CanRead(document));

    public Task<ImportResult> ImportAsync(string path, CancellationToken ct = default, IProgress<ImportProgress>? progress = null) =>
        Task.Run(() => Import(path, ct, progress), ct);

    public ImportResult Import(string path, CancellationToken ct = default, IProgress<ImportProgress>? progress = null)
    {
        var sw = Stopwatch.StartNew();
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("No se encuentra el archivo.", path);
        if (info.Length > MaxFileSize) throw new UnsupportedSchematicException($"El archivo supera el máximo de {MaxFileSize / (1 << 20)} MiB.");

        var ctx = new ImportContext(ct, progress);
        ctx.Report("Leyendo archivo", 0);

        NbtDocument document;
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
        {
            document = NbtSerializer.Read(fs);
        }
        ct.ThrowIfCancellationRequested();

        var reader = DetectReader(document)
            ?? throw new UnsupportedSchematicException("El contenido NBT no corresponde a ningún formato compatible (.schem, .schematic, .litematic, .nbt).");

        var ext = info.Extension.ToLowerInvariant();
        if (!reader.Extensions.Contains(ext))
            ctx.Warn($"La extensión '{ext}' no coincide con el contenido; se ha detectado {reader.FormatName}.");

        var schematic = reader.Read(document, ctx);
        schematic.SourcePath = info.FullName;
        schematic.Name ??= Path.GetFileNameWithoutExtension(info.Name);
        schematic.Warnings.AddRange(ctx.Warnings);

        ctx.Report("Analizando", 0.99);
        var analysis = SchematicAnalyzer.Analyze(schematic, ct);
        ctx.Report("Completado", 1);
        return new ImportResult(schematic, analysis, ctx.Warnings, document.Compression, info.Length, sw.Elapsed);
    }
}
