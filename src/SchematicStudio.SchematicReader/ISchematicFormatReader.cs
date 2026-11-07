using SchematicStudio.Core.Model;
using SchematicStudio.Core.Nbt;

namespace SchematicStudio.SchematicReader;

/// <summary>Lector de un formato concreto. Trabaja sobre el documento NBT ya descomprimido.</summary>
public interface ISchematicFormatReader
{
    /// <summary>Nombre corto del formato para el registro.</summary>
    string FormatName { get; }

    /// <summary>Extensiones asociadas (en minúsculas, con punto).</summary>
    IReadOnlyList<string> Extensions { get; }

    /// <summary>Indica si la estructura del documento corresponde a este formato.</summary>
    bool CanRead(NbtDocument document);

    Schematic Read(NbtDocument document, ImportContext context);
}

public sealed record ImportProgress(string Stage, double Fraction);

/// <summary>Contexto de importación: cancelación, progreso y advertencias.</summary>
public sealed class ImportContext(CancellationToken cancellationToken, IProgress<ImportProgress>? progress)
{
    public CancellationToken CancellationToken { get; } = cancellationToken;
    public List<string> Warnings { get; } = new();

    public void Report(string stage, double fraction) => progress?.Report(new ImportProgress(stage, Math.Clamp(fraction, 0, 1)));
    public void ThrowIfCancelled() => CancellationToken.ThrowIfCancellationRequested();
    public void Warn(string message) => Warnings.Add(message);
}

public sealed class UnsupportedSchematicException(string message) : Exception(message);
