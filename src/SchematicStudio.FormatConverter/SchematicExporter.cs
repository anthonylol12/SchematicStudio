using System.Diagnostics;
using SchematicStudio.ConversionEngine;
using SchematicStudio.Core.Legacy;
using SchematicStudio.Core.Model;
using SchematicStudio.Core.Nbt;
using SchematicStudio.SchematicReader;
using SchematicStudio.SchematicWriter;
using SchematicStudio.VersionDatabase;

namespace SchematicStudio.FormatConverter;

public enum ExportFormat
{
    SpongeV3,
    SpongeV2,
    McEdit,
    Litematica,
    StructureNbt,
}

public static class BlockEntityCarriers
{
    /// <summary>Partes de nombre de los bloques que pueden guardar contenido (entidad de bloque) en alguna versión.</summary>
    private static readonly string[] Patterns =
    [
        "chest", "sign", "banner", "skull", "head", "bed", "spawner", "shulker_box", "flower_pot", "furnace", "smoker",
        "dispenser", "dropper", "hopper", "brewing_stand", "enchanting_table", "beacon", "jukebox", "note_block",
        "command_block", "structure_block", "comparator", "daylight_detector", "end_portal", "end_gateway", "moving_piston",
        "barrel", "lectern", "campfire", "bell", "beehive", "bee_nest", "conduit", "jigsaw", "sculk", "bookshelf",
        "decorated_pot", "crafter", "vault", "shelf", "creaking_heart", "suspicious_", "trapped_chest", "copper_golem",
    ];

    public static bool Fits(string blockEntityId, string blockPath)
    {
        var id = blockEntityId.Contains(':') ? blockEntityId[(blockEntityId.IndexOf(':') + 1)..] : blockEntityId;
        id = id.ToLowerInvariant();
        if (id.Length > 0 && blockPath.Contains(id, StringComparison.Ordinal)) return true;
        // Un estante de cofre «chiseled_bookshelf» sí guarda libros, pero una librería normal no.
        if (blockPath == "bookshelf") return false;
        return Patterns.Any(p => blockPath.Contains(p, StringComparison.Ordinal));
    }
}

public static class ExportFormatInfo
{
    public static IReadOnlyList<ExportFormat> All { get; } =
        [ExportFormat.SpongeV3, ExportFormat.SpongeV2, ExportFormat.McEdit, ExportFormat.Litematica, ExportFormat.StructureNbt];

    public static string Extension(ExportFormat f) => f switch
    {
        ExportFormat.SpongeV3 or ExportFormat.SpongeV2 => ".schem",
        ExportFormat.McEdit => ".schematic",
        ExportFormat.Litematica => ".litematic",
        _ => ".nbt",
    };

    /// <summary>
    /// Nombre de archivo propuesto al exportar, seguro para cargarlo desde el juego: WorldEdit toma lo
    /// que va tras el último punto como extensión (`//schem load casa_1.12.2` falla con «Invalid file
    /// extension») y separa los argumentos por espacios; `/place template` solo admite minúsculas.
    /// Por eso solo se dejan letras, números, '_' y '-', y la versión se escribe con guiones (1-12-2).
    /// </summary>
    public static string SuggestedFileName(string baseName, string versionId, ExportFormat format)
    {
        static string Clean(string s)
        {
            var sb = new System.Text.StringBuilder(s.Length);
            foreach (var c in s.Normalize(System.Text.NormalizationForm.FormD))
            {
                if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
                if (c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_') sb.Append(c);
                else if (c is '-' or '.') sb.Append('-');
                else sb.Append('_');
            }
            return sb.ToString().Trim('_', '-');
        }
        var name = Clean(baseName);
        if (name.Length == 0) name = "construccion";
        var file = $"{name}_{Clean(versionId)}";
        if (format == ExportFormat.StructureNbt) file = file.ToLowerInvariant();
        return file + Extension(format);
    }

    /// <summary>Cómo cargar en el juego el archivo exportado (para el registro).</summary>
    public static string LoadInstructions(ExportFormat format, string filePath)
    {
        var file = System.IO.Path.GetFileName(filePath);
        var spaces = file.Contains(' ')
            ? " El nombre tiene espacios: cámbialos por '_' antes de cargarlo, o WorldEdit no lo encontrará."
            : "";
        return format switch
        {
            ExportFormat.SpongeV3 or ExportFormat.SpongeV2 or ExportFormat.McEdit =>
                $"Para cargarlo con WorldEdit: copia el archivo a plugins/WorldEdit/schematics (servidor) o config/worldedit/schematics (Forge/Fabric) " +
                $"y escribe «//schem load {file}» (con la extensión) y después «//paste -a» (la -a evita pegar el aire y borrar el terreno)." + spaces +
                (format == ExportFormat.McEdit ? " Con Schematica: cópialo a .minecraft/schematics." : ""),
            ExportFormat.Litematica => "Para cargarlo con Litematica: cópialo a .minecraft/schematics y ábrelo desde el menú de Litematica (Load Schematics).",
            _ => $"Para cargarlo: cópialo a <mundo>/generated/minecraft/structures y usa un bloque de estructuras (modo Load, nombre «{System.IO.Path.GetFileNameWithoutExtension(file)}») " +
                 $"o «/place template minecraft:{System.IO.Path.GetFileNameWithoutExtension(file)}».",
        };
    }

    public static string DisplayName(ExportFormat f) => f switch
    {
        ExportFormat.SpongeV3 => ".schem — Sponge v3 (WorldEdit 7.3+, FAWE)",
        ExportFormat.SpongeV2 => ".schem — Sponge v2 (WorldEdit 7.0–7.2, FAWE)",
        ExportFormat.McEdit => ".schematic — MCEdit / WorldEdit 6 (1.12.2 o anterior)",
        ExportFormat.Litematica => ".litematic — Litematica",
        _ => ".nbt — Estructura de Minecraft",
    };

    /// <summary>.schematic usa IDs numéricos (≤ 1.12.2); el resto, nombres de bloque (1.13+).</summary>
    public static bool RequiresLegacy(ExportFormat f) => f == ExportFormat.McEdit;

    public static bool IsCompatible(ExportFormat f, GameVersion v) => RequiresLegacy(f) == v.IsLegacy;

    /// <summary>Formato más adecuado para una versión: .schem v3 desde 1.20.4, v2 antes, .schematic en legacy.</summary>
    public static ExportFormat Recommended(GameVersion v) =>
        v.IsLegacy ? ExportFormat.McEdit : v.DataVersion >= 3700 ? ExportFormat.SpongeV3 : ExportFormat.SpongeV2;
}

public sealed record ExportRequest
{
    public required Schematic Source { get; init; }
    public required GameVersion SourceVersion { get; init; }
    public required GameVersion TargetVersion { get; init; }
    public required ExportFormat Format { get; init; }

    /// <summary>Conversión ya revisada por el usuario (con sus cambios manuales); se usa si su destino coincide.</summary>
    public VersionConversion? ReviewedConversion { get; init; }
    public ConversionOptions? ConversionOptions { get; init; }
    public bool IncludeAir { get; init; } = true;

    /// <summary>
    /// Los bloques «sin equivalencia» se exportan con la opción más parecida de su misma forma aunque
    /// no alcance la similitud mínima (en lugar de aire). Se indica en el informe.
    /// </summary>
    public bool ApproximateUnmatched { get; init; } = true;
}

/// <summary>Resultado de preparar una exportación: lo que se va a escribir y qué se pierde.</summary>
public sealed class ExportPlan
{
    public required ExportRequest Request { get; init; }
    public required Schematic Prepared { get; init; }
    public required WriterInput WriterInput { get; init; }
    public VersionConversion? Conversion { get; init; }
    public List<string> Errors { get; } = new();
    public List<string> Warnings { get; } = new();
    public List<string> Info { get; } = new();

    /// <summary>Bloques que no existen en la versión de destino y se escribirán como aire.</summary>
    public long LostBlocks { get; set; }
    public long TotalBlocks { get; set; }
    public bool CanExport => Errors.Count == 0;
}

public sealed record ExportResult(string Path, long FileSize, bool Verified, long Mismatches, IReadOnlyList<string> VerificationNotes, string? BackupPath, TimeSpan Duration);

/// <summary>
/// Exportación real entre formatos y versiones: prepara (conversión de versión, nombres de la versión
/// de destino, IDs legacy), valida, escribe en un archivo temporal, lo vuelve a leer y lo compara
/// bloque a bloque, y solo entonces lo coloca en su destino. Nunca sobrescribe el archivo original.
/// </summary>
public static class SchematicExporter
{
    public static ExportPlan Plan(ExportRequest request, BlockDatabase db, CancellationToken ct = default)
    {
        var target = request.TargetVersion;
        var format = request.Format;

        // 0) Catálogo oficial de bloques de la versión de destino (propiedades y valores válidos), generado
        // con el propio juego la primera vez. Sin él, la conversión usa solo los datos de los blockstates.
        string? schemaError = null;
        if (!target.IsLegacy && db.Schema(target) is null && target.Source.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            db.EnsureSchema(target, out schemaError, ct);

        // 1) Conversión de versión (si hace falta). Se reutiliza la revisada por el usuario si su destino coincide.
        VersionConversion? conversion = null;
        Schematic prepared = request.Source;
        if (request.ReviewedConversion is { } reviewed && reviewed.Target.Id == target.Id && reviewed.Original == request.Source)
        {
            conversion = reviewed;
            prepared = reviewed.Converted;
        }
        else if (request.SourceVersion.Id != target.Id || NeedsConversion(request.Source, target))
        {
            conversion = VersionConversion.Run(request.Source, request.SourceVersion, target, db, request.ConversionOptions, ct);
            prepared = conversion.Converted;
        }

        // 1b) Bloques sin equivalencia: mejor candidato de su misma forma (sin modificar la conversión revisada).
        var approximations = new List<string>();
        if (conversion is not null && request.ApproximateUnmatched)
        {
            var fallback = new Dictionary<BlockState, BlockState>();
            foreach (var e in conversion.Entries.Where(e => e.NeedsReview && e.Candidates.Count > 0))
            {
                var best = e.Candidates[0];
                foreach (var i in e.PaletteIndices)
                {
                    var original = conversion.Original.Palette[i];
                    fallback[original] = conversion.TransferState(original, best.Name);
                }
                approximations.Add($"{Short(e.Original)} → {Short(best.Name)} ({best.Percent} %, {e.Count:N0})");
            }
            if (fallback.Count > 0)
                prepared = prepared.WithPalette(prepared.Palette.Select(p => fallback.GetValueOrDefault(p, p)).ToList());
        }

        // 1c) DataVersion que se escribe. Si se exporta una construcción moderna a una versión MÁS NUEVA, se
        // conserva su DataVersion y sus nombres originales: Minecraft, WorldEdit y Litematica aplican al cargar
        // el DataFixer oficial, que también actualiza el contenido de cofres, carteles y entidades.
        // Para versiones iguales o anteriores (no hay DataFixer hacia atrás) se escribe el de destino.
        int sourceDv = request.Source.DataVersion;
        bool upgrade = !target.IsLegacy && !request.SourceVersion.IsLegacy && sourceDv > 0 && sourceDv < target.DataVersion;
        int writeDataVersion = upgrade ? sourceDv : target.DataVersion;

        // 2) Estado final de cada entrada de la paleta.
        var palette = new BlockState?[prepared.Palette.Count];
        LegacyBlockReverseMapping.LegacyId[]? legacy = ExportFormatInfo.RequiresLegacy(format) ? new LegacyBlockReverseMapping.LegacyId[palette.Length] : null;
        var counts = prepared.Blocks.CountUsage(prepared.Palette.Count, ct);
        var lost = new Dictionary<string, long>(StringComparer.Ordinal);
        var approximated = new SortedSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < palette.Length; i++)
        {
            var state = prepared.Palette[i];
            if (state.IsEmpty)
            {
                palette[i] = state.Name == "minecraft:structure_void" ? null : BlockState.Air;
                continue;
            }
            // Los bloques de mods (otro espacio de nombres) se conservan; los IDs legacy desconocidos solo valen en .schematic.
            bool exists = state.Namespace == "schematicstudio" ? legacy is not null
                : target.Contains(BlockRenames.Normalize(state.Name)) || state.Namespace != "minecraft";
            if (!exists)
            {
                if (counts[i] > 0) lost[state.Name] = lost.GetValueOrDefault(state.Name) + counts[i];
                palette[i] = BlockState.Air;
                continue;
            }

            if (legacy is not null)
            {
                if (LegacyBlockReverseMapping.TryMap(state, out var id, out var exact))
                {
                    legacy[i] = id;
                    palette[i] = LegacyBlockMapping.Map(id.Id, id.Data);
                    if (!exact && counts[i] > 0) approximated.Add(state.Path);
                }
                else
                {
                    if (counts[i] > 0) lost[state.Name] = lost.GetValueOrDefault(state.Name) + counts[i];
                    palette[i] = BlockState.Air;
                }
                continue;
            }

            // Nombre que tenía el bloque en la versión de destino (grass, chain, grass_path...).
            var name = BlockRenames.NameInVersion(BlockRenames.Normalize(state.Name), writeDataVersion);
            palette[i] = name == state.Name ? state : new BlockState(name, state.Properties);
        }

        // 2b) Entidades de bloque cuyo bloque se exporta como aire o vacío (p. ej. un estante que no existe en la
        // versión de destino): el juego las ignoraría o las dejaría huérfanas, así que no se escriben.
        // También las de un bloque sustituido por otro que no puede tener contenido (un estante → tablones).
        var orphanBlockEntities = prepared.BlockEntities
            .Where(be => prepared.Contains(be.Position.X, be.Position.Y, be.Position.Z) &&
                         (palette[prepared.GetPaletteIndex(be.Position.X, be.Position.Y, be.Position.Z)] is not { IsAir: false } target ||
                          !BlockEntityCarriers.Fits(be.Id, target.Path)))
            .ToList();
        if (orphanBlockEntities.Count > 0)
        {
            prepared = prepared.WithPalette(prepared.Palette.ToList()); // copia: la construcción mostrada no se toca
            foreach (var be in orphanBlockEntities) prepared.BlockEntities.Remove(be);
        }

        var plan = new ExportPlan
        {
            Request = request,
            Prepared = prepared,
            Conversion = conversion,
            WriterInput = new WriterInput
            {
                Schematic = prepared,
                Palette = palette,
                LegacyPalette = legacy,
                DataVersion = writeDataVersion,
                IncludeAir = request.IncludeAir,
            },
            TotalBlocks = Enumerable.Range(0, counts.Length).Where(i => i < prepared.Palette.Count && !prepared.Palette[i].IsEmpty).Sum(i => counts[i]),
            LostBlocks = lost.Values.Sum(),
        };

        // 3) Validación.
        if (!ExportFormatInfo.IsCompatible(format, target))
        {
            plan.Errors.Add(ExportFormatInfo.RequiresLegacy(format)
                ? $"El formato .schematic usa IDs numéricos y solo sirve para 1.12.2 o anteriores. Elige una versión legacy o exporta a .schem/.litematic/.nbt."
                : $"{ExportFormatInfo.Extension(format)} usa nombres de bloque de 1.13+. Para {target.Id} exporta a .schematic.");
        }
        if (format is ExportFormat.SpongeV2 or ExportFormat.SpongeV3 or ExportFormat.McEdit &&
            (prepared.Width > ushort.MaxValue || prepared.Height > ushort.MaxValue || prepared.Length > ushort.MaxValue))
            plan.Errors.Add($"{ExportFormatInfo.Extension(format)} no admite dimensiones mayores de 65535.");

        if (conversion is not null)
        {
            var sum = conversion.Summary();
            plan.Info.Add($"Conversión de versión {conversion.Source.Id} → {target.Id}: {sum.Kept:N0} bloques conservados, {sum.Replaced:N0} sustituidos ({sum.Manual:N0} manuales).");
        }
        if (schemaError is not null)
            plan.Warnings.Add($"No se pudo obtener el catálogo oficial de bloques de {target.Id} ({schemaError}); las propiedades se ajustan con datos aproximados.");
        else if (db.Schema(target) is not null)
            plan.Info.Add($"Propiedades comprobadas con el catálogo oficial de bloques de Minecraft {target.Id}.");
        if (upgrade)
            plan.Info.Add($"Se escribe con el DataVersion del original ({sourceDv}) y sus nombres de bloque: Minecraft {target.Id} " +
                          "(y WorldEdit/Litematica) lo actualizan al cargarlo con su DataFixer oficial, incluido el contenido de cofres, carteles y entidades.");
        if (!target.IsLegacy && sourceDv > target.DataVersion && (prepared.BlockEntities.Count > 0 || prepared.Entities.Count > 0))
            plan.Warnings.Add($"El original es de una versión más nueva (DataVersion {sourceDv}). Los bloques se adaptan a {target.Id}, " +
                              "pero el contenido de cofres, carteles y entidades se copia tal cual: Minecraft no puede convertir datos hacia atrás y parte puede perderse.");
        if (approximations.Count > 0)
            plan.Warnings.Add($"Sin equivalencia suficiente; se usa la opción más parecida por debajo del mínimo: {string.Join(", ", approximations.Take(12))}{(approximations.Count > 12 ? "…" : "")}. Revísalo en «Conversiones» si prefieres otro bloque.");
        if (lost.Count > 0)
            plan.Warnings.Add($"{plan.LostBlocks:N0} bloques no existen en {target.Id} y se exportarán como aire: " +
                              string.Join(", ", lost.OrderByDescending(kv => kv.Value).Take(12).Select(kv => $"{Short(kv.Key)} ({kv.Value:N0})")) +
                              (lost.Count > 12 ? "…" : "") + ". Puedes elegirles un sustituto en «Conversiones».");
        if (orphanBlockEntities.Count > 0)
            plan.Warnings.Add($"{orphanBlockEntities.Count:N0} entidades de bloque (contenido de cofres, carteles...) no se exportan porque su bloque se exporta como aire o se sustituye por uno que no puede guardarlas: " +
                              string.Join(", ", orphanBlockEntities.GroupBy(b => Short(b.Id)).OrderByDescending(g => g.Count()).Take(8).Select(g => $"{g.Key} ({g.Count()})")) + ".");
        if (approximated.Count > 0)
            plan.Warnings.Add($"Propiedades que no se pueden representar con IDs legacy (se usa la variante más cercana): {string.Join(", ", approximated.Take(15))}{(approximated.Count > 15 ? "…" : "")}.");
        if (format == ExportFormat.StructureNbt && (prepared.Width > StructureNbtWriter.StructureBlockLimit || prepared.Height > StructureNbtWriter.StructureBlockLimit || prepared.Length > StructureNbtWriter.StructureBlockLimit))
            plan.Warnings.Add($"La estructura mide {prepared.Width}×{prepared.Height}×{prepared.Length}: el bloque de estructuras solo carga hasta 48×48×48 desde su interfaz. Usa /place template para tamaños mayores.");
        if (format == ExportFormat.StructureNbt && prepared.Origin != Int3.Zero)
            plan.Info.Add($"Las estructuras .nbt no guardan punto de origen: se colocan desde su esquina mínima (el origen actual es {prepared.Origin}).");
        if (format == ExportFormat.StructureNbt && prepared.Volume > 4_000_000 && request.IncludeAir)
            plan.Warnings.Add("La estructura es muy grande y se incluirá el aire: el archivo puede ser lento de generar y cargar.");
        if (format == ExportFormat.McEdit && prepared.BlockEntities.Count > 0)
            plan.Warnings.Add("Las entidades de bloque (cofres, carteles...) se copian con su formato moderno; versiones antiguas pueden no leer todo su contenido.");
        if (format == ExportFormat.McEdit && target.Id != "1.12.2")
            plan.Info.Add($"IDs numéricos válidos en {target.Id} (tabla legacy).");
        if (request.Source.SourceFormat == SchematicFormat.McEdit && request.Source.Entities.Count > 0)
            plan.Warnings.Add("Las entidades del archivo .schematic original usaban coordenadas absolutas del mundo.");
        if (prepared.Warnings.Any(w => w.Contains("biomas", StringComparison.OrdinalIgnoreCase)))
            plan.Warnings.Add("Los biomas del archivo original no se exportan.");

        return plan;
    }

    private static bool NeedsConversion(Schematic s, GameVersion target) =>
        s.Palette.Any(p => !p.IsEmpty && p.Namespace == "minecraft" && !target.Contains(BlockRenames.Normalize(p.Name)));

    public static NbtDocument Serialize(ExportPlan plan) => plan.Request.Format switch
    {
        ExportFormat.SpongeV3 => SpongeSchematicWriter.Write(plan.WriterInput, 3),
        ExportFormat.SpongeV2 => SpongeSchematicWriter.Write(plan.WriterInput, 2),
        ExportFormat.McEdit => McEditSchematicWriter.Write(plan.WriterInput),
        ExportFormat.Litematica => LitematicaWriter.Write(plan.WriterInput),
        _ => StructureNbtWriter.Write(plan.WriterInput),
    };

    /// <summary>Escribe, verifica y coloca el archivo. Lanza si el plan tiene errores o la ruta es el archivo original.</summary>
    public static ExportResult Export(ExportPlan plan, string path, CancellationToken ct = default)
    {
        if (!plan.CanExport) throw new InvalidOperationException(string.Join(" ", plan.Errors));
        var sw = Stopwatch.StartNew();
        var full = Path.GetFullPath(path);
        if (plan.Request.Source.SourcePath is { } original && string.Equals(Path.GetFullPath(original), full, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("No se puede sobrescribir el archivo original. Elige otro nombre.");

        var expectedExt = ExportFormatInfo.Extension(plan.Request.Format);
        if (!full.EndsWith(expectedExt, StringComparison.OrdinalIgnoreCase)) full += expectedExt;
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);

        var document = Serialize(plan);
        ct.ThrowIfCancellationRequested();
        var temp = full + ".tmp-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
                NbtSerializer.Write(fs, document with { Compression = NbtCompression.GZip });

            var (mismatches, notes) = Verify(plan, temp, ct);

            string? backup = null;
            if (File.Exists(full))
            {
                backup = full + ".bak";
                File.Copy(full, backup, overwrite: true);
            }
            File.Move(temp, full, overwrite: true);
            return new ExportResult(full, new FileInfo(full).Length, mismatches == 0, mismatches, notes, backup, sw.Elapsed);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    /// <summary>Vuelve a leer el archivo escrito con los lectores de Schematic Studio y lo compara con lo previsto.</summary>
    public static (long mismatches, List<string> notes) Verify(ExportPlan plan, string writtenPath, CancellationToken ct = default)
    {
        var notes = new List<string>();
        var read = new SchematicImporter().Import(writtenPath, ct).Schematic;
        var expected = plan.Prepared;
        var input = plan.WriterInput;

        if ((read.Width, read.Height, read.Length) != (expected.Width, expected.Height, expected.Length))
        {
            notes.Add($"Dimensiones distintas: {read.Width}×{read.Height}×{read.Length} frente a {expected.Width}×{expected.Height}×{expected.Length}.");
            return (expected.Volume, notes);
        }

        bool legacy = input.LegacyPalette is not null;
        if (legacy) return VerifyLegacy(plan, writtenPath, read, notes, ct);
        // Estado esperado tras la lectura por cada índice de paleta.
        var expectedKey = new string[expected.Palette.Count];
        for (int i = 0; i < expectedKey.Length; i++)
        {
            var st = input.Palette[i];
            bool empty = st is null || st.IsAir && plan.Request.Format == ExportFormat.StructureNbt && !input.IncludeAir;
            expectedKey[i] = empty ? "<vacío>" : st!.IsAir ? "minecraft:air" : st.ToString();
        }
        var readKey = new string[read.Palette.Count];
        for (int i = 0; i < readKey.Length; i++)
        {
            var st = read.Palette[i];
            readKey[i] = st.Name == "minecraft:structure_void" ? "<vacío>" : st.IsAir ? "minecraft:air" : st.ToString();
        }

        long mismatches = 0;
        for (int y = 0; y < expected.Height; y++)
        {
            ct.ThrowIfCancellationRequested();
            for (int z = 0; z < expected.Length; z++)
            for (int x = 0; x < expected.Width; x++)
            {
                var e = expectedKey[expected.GetPaletteIndex(x, y, z)];
                var r = readKey[read.GetPaletteIndex(x, y, z)];
                if (e == r || e == "<vacío>" && r == "minecraft:air" && plan.Request.Format != ExportFormat.StructureNbt) continue;
                if (mismatches < 5) notes.Add($"({x}, {y}, {z}): se esperaba {e} y se leyó {r}.");
                mismatches++;
            }
        }

        if (read.BlockEntities.Count != expected.BlockEntities.Count)
            notes.Add($"Entidades de bloque: {read.BlockEntities.Count} leídas de {expected.BlockEntities.Count}.");
        mismatches += VerifyOrigin(plan, read, notes);
        if (read.Entities.Count != expected.Entities.Count)
            notes.Add($"Entidades: {read.Entities.Count} leídas de {expected.Entities.Count}.");
        if (read.DataVersion != input.DataVersion && !legacy)
            notes.Add($"DataVersion leído {read.DataVersion}, esperado {input.DataVersion}.");
        if (mismatches == 0)
            notes.Insert(0, $"Verificado: el archivo se ha vuelto a leer y sus {expected.Volume:N0} posiciones coinciden con lo exportado.");
        return (mismatches, notes);
    }

    /// <summary>
    /// .schematic: se comparan los id:data escritos posición a posición (al leerlo, la app combina las mitades
    /// de puertas y plantas dobles, así que comparar estados modernos no sería exacto).
    /// </summary>
    private static (long, List<string>) VerifyLegacy(ExportPlan plan, string path, Schematic read, List<string> notes, CancellationToken ct)
    {
        var expected = plan.Prepared;
        var legacy = plan.WriterInput.LegacyPalette!;
        var root = NbtSerializer.ReadFile(path).Root;
        var blocks = root.Get<NbtByteArray>("Blocks").Value;
        var data = root.Get<NbtByteArray>("Data").Value;
        byte[]? add = root.TryGet<NbtByteArray>("AddBlocks", out var a) ? a.Value : null;
        long mismatches = 0;
        int i = 0;
        for (int y = 0; y < expected.Height; y++)
        {
            ct.ThrowIfCancellationRequested();
            for (int z = 0; z < expected.Length; z++)
            for (int x = 0; x < expected.Width; x++, i++)
            {
                int id = blocks[i] & 0xFF;
                if (add is not null && (i >> 1) < add.Length) id |= (i & 1) == 0 ? (add[i >> 1] & 0x0F) << 8 : (add[i >> 1] & 0xF0) << 4;
                var e = legacy[expected.GetPaletteIndex(x, y, z)];
                if (e.Id == id && e.Data == (data[i] & 0x0F)) continue;
                if (mismatches < 5) notes.Add($"({x}, {y}, {z}): se esperaba {e.Id}:{e.Data} y se leyó {id}:{data[i] & 0x0F}.");
                mismatches++;
            }
        }
        if (read.BlockEntities.Count != expected.BlockEntities.Count)
            notes.Add($"Entidades de bloque: {read.BlockEntities.Count} leídas de {expected.BlockEntities.Count}.");
        mismatches += VerifyOrigin(plan, read, notes);
        if (mismatches == 0)
            notes.Insert(0, $"Verificado: el archivo se ha vuelto a leer y sus {expected.Volume:N0} posiciones tienen los id:data previstos.");
        return (mismatches, notes);
    }

    /// <summary>Comprueba que el punto de pegado (y la posición en el mundo, si el formato la guarda) se conserva.</summary>
    private static int VerifyOrigin(ExportPlan plan, Schematic read, List<string> notes)
    {
        var expected = plan.Prepared;
        var format = plan.Request.Format;
        int problems = 0;
        if (format != ExportFormat.StructureNbt && read.Origin != expected.Origin)
        {
            notes.Add($"Origen de pegado distinto: se leyó ({read.Origin}) y se esperaba ({expected.Origin}).");
            problems++;
        }
        bool storesWorld = format is ExportFormat.SpongeV2 or ExportFormat.McEdit || format == ExportFormat.SpongeV3 && expected.WorldOrigin is not null;
        // La posición se ajusta a la altura del mundo de destino al escribir (ver WorldHeight.Fit).
        var expectedWorld = SchematicStudio.SchematicWriter.WorldHeight.Fit(expected,
            format == ExportFormat.McEdit ? 0 : plan.WriterInput.DataVersion)
            ?? (format == ExportFormat.McEdit ? expected.Origin : null); // .schematic sin posición: esquina en (0, 0, 0)
        if (storesWorld && (read.WorldOrigin ?? Int3.Zero) != (expectedWorld ?? Int3.Zero))
        {
            notes.Add($"Posición en el mundo distinta: se leyó ({read.WorldOrigin}) y se esperaba ({expectedWorld}).");
            problems++;
        }
        return problems;
    }

    private static string Short(string name) => name.Contains(':') ? name[(name.IndexOf(':') + 1)..] : name;
}
