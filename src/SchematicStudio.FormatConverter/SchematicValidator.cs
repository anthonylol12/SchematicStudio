using SchematicStudio.Core.Model;
using SchematicStudio.Core.Versions;
using SchematicStudio.SchematicReader;
using SchematicStudio.VersionDatabase;

namespace SchematicStudio.FormatConverter;

/// <summary>Resultado de validar un archivo: errores (el juego no lo cargará bien), avisos e información.</summary>
public sealed record ValidationReport(string Path, string Format, string Version)
{
    public List<string> Errors { get; } = new();
    public List<string> Warnings { get; } = new();
    public List<string> Info { get; } = new();
    public bool IsValid => Errors.Count == 0;

    public string Summary =>
        IsValid
            ? Warnings.Count == 0 ? "Válido: no se ha encontrado ningún problema." : $"Válido, con {Warnings.Count} aviso(s)."
            : $"{Errors.Count} error(es) y {Warnings.Count} aviso(s).";
}

/// <summary>
/// Comprueba un archivo de construcción sin modificarlo: que se pueda leer, que sus bloques y propiedades existan
/// en la versión que declara (lista de bloques de los .jar y catálogo oficial si está generado), y que las entidades
/// de bloque y entidades estén dentro de la construcción y sobre un bloque.
/// </summary>
public static class SchematicValidator
{
    public static ValidationReport Validate(string path, BlockDatabase? db, CancellationToken ct = default)
    {
        ImportResult imported;
        try
        {
            imported = new SchematicImporter().Import(path, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var failed = new ValidationReport(path, "—", "—");
            failed.Errors.Add($"No se puede leer: {ex.Message}");
            return failed;
        }
        return Validate(imported, db, path);
    }

    public static ValidationReport Validate(ImportResult imported, BlockDatabase? db, string path)
    {
        var s = imported.Schematic;
        var a = imported.Analysis;
        var report = new ValidationReport(path, SchematicFormatInfo.DisplayName(s.SourceFormat), MinecraftVersions.Describe(s.DataVersion, s.VersionHint));
        report.Info.Add($"Dimensiones {s.Width} × {s.Height} × {s.Length}, {a.TotalBlocks:N0} bloques, {a.BlockTypes.Count} tipos, {a.BlockEntityCount} entidades de bloque, {a.EntityCount} entidades.");
        foreach (var w in imported.Warnings) report.Warnings.Add(w);

        // Bloques y propiedades frente a la versión declarada.
        var version = db?.ForDataVersion(s.DataVersion);
        if (db is null) report.Warnings.Add("Base de datos de bloques no disponible: no se comprueban los bloques frente a la versión.");
        else if (version is null) report.Warnings.Add($"La versión del archivo ({report.Version}) no está instalada: no se pueden comprobar sus bloques.");
        else
        {
            var counts = s.Blocks.CountUsage(s.Palette.Count);
            var schema = version.IsLegacy ? null : db.Schema(version);
            var unknown = new SortedDictionary<string, long>(StringComparer.Ordinal);
            var badProps = new SortedSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < s.Palette.Count; i++)
            {
                var state = s.Palette[i];
                if (counts[i] == 0 || state.IsEmpty) continue;
                var name = BlockRenames.Normalize(state.Name);
                if (!version.Contains(name)) { unknown[state.Name] = unknown.GetValueOrDefault(state.Name) + counts[i]; continue; }
                if (schema is not null && schema.Contains(name))
                {
                    var changes = new List<string>();
                    schema.Sanitize(new BlockState(name, state.Properties), changes);
                    foreach (var c in changes) badProps.Add($"{state.Name}: {c}");
                }
            }
            foreach (var (name, count) in unknown)
                report.Errors.Add($"{name} no existe en {version.Id} ({count:N0} bloques).");
            foreach (var p in badProps.Take(50))
                report.Errors.Add($"Propiedad no válida en {version.Id}: {p}.");
            if (badProps.Count > 50) report.Errors.Add($"… y {badProps.Count - 50} propiedades no válidas más.");
            if (schema is null && !version.IsLegacy)
                report.Info.Add($"Sin catálogo oficial de {version.Id}: solo se comprueban los nombres de bloque (se genera al convertir o exportar a esa versión).");
            int unused = Enumerable.Range(0, s.Palette.Count).Count(i => counts[i] == 0 && !s.Palette[i].IsEmpty);
            if (unused > 0) report.Info.Add($"{unused} entrada(s) de la paleta sin usar (no es un error).");
        }

        // Entidades de bloque.
        var seen = new HashSet<Int3>();
        int outside = 0, onEmpty = 0, duplicated = 0;
        foreach (var be in s.BlockEntities)
        {
            if (!s.Contains(be.Position.X, be.Position.Y, be.Position.Z)) { outside++; continue; }
            if (!seen.Add(be.Position)) duplicated++;
            if (s.GetBlock(be.Position.X, be.Position.Y, be.Position.Z).IsEmpty) onEmpty++;
        }
        if (outside > 0) report.Errors.Add($"{outside} entidad(es) de bloque fuera de la construcción.");
        if (duplicated > 0) report.Errors.Add($"{duplicated} entidad(es) de bloque repetidas en la misma posición.");
        if (onEmpty > 0) report.Warnings.Add($"{onEmpty} entidad(es) de bloque sobre aire o posiciones vacías (el juego las ignora).");

        int entitiesOutside = s.Entities.Count(e => e.Position.X < 0 || e.Position.Y < 0 || e.Position.Z < 0 ||
                                                    e.Position.X > s.Width || e.Position.Y > s.Height || e.Position.Z > s.Length);
        if (entitiesOutside > 0) report.Warnings.Add($"{entitiesOutside} entidad(es) fuera de los límites de la construcción.");

        // Límites de los formatos.
        if (s.SourceFormat == SchematicFormat.StructureNbt && (s.Width > 48 || s.Height > 48 || s.Length > 48))
            report.Info.Add("Mayor de 48×48×48: el bloque de estructuras no la carga desde su interfaz; usa /place template.");
        if (s.SourceFormat == SchematicFormat.McEdit && s.DataVersion > 0)
            report.Warnings.Add(".schematic con DataVersion moderno: los IDs numéricos solo son válidos hasta 1.12.2.");
        if (a.StructureVoidCount > 0) report.Info.Add($"{a.StructureVoidCount:N0} posiciones vacías (structure void): al pegar no reemplazan lo que haya.");
        report.Info.Add($"Origen (pegado) {s.Origin}; posición en el mundo {s.WorldOrigin?.ToString() ?? "no guardada"}.");
        return report;
    }
}
