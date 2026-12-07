using SchematicStudio.BlockMatcher;
using SchematicStudio.Core.Analysis;
using SchematicStudio.Core.Model;
using SchematicStudio.VersionDatabase;

namespace SchematicStudio.ConversionEngine;

public enum SubstitutionStatus
{
    /// <summary>El bloque existe en la versión de destino y se conserva igual.</summary>
    Kept,
    /// <summary>Existe con otro nombre en la versión de destino.</summary>
    Renamed,
    /// <summary>Se conserva el bloque pero se han quitado propiedades que no existen en el destino.</summary>
    PropertiesAdjusted,
    /// <summary>Sustituido automáticamente por el bloque más parecido.</summary>
    Replaced,
    /// <summary>Sustituido por una regla personalizada guardada.</summary>
    Rule,
    /// <summary>Elegido manualmente por el usuario.</summary>
    Manual,
    /// <summary>No hay ninguna alternativa suficientemente parecida: requiere revisión.</summary>
    NoEquivalent,
}

public sealed record ConversionOptions
{
    /// <summary>Similitud mínima (0–1) para aceptar una sustitución automática.</summary>
    public double MinSimilarity { get; init; } = 0.60;
    public SubstitutionRuleSet? Rules { get; init; }
}

/// <summary>Resultado para un tipo de bloque (todos sus estados).</summary>
public sealed class SubstitutionEntry
{
    public required string Original { get; init; }
    public required ShapeClass Shape { get; init; }
    public required IReadOnlyList<int> PaletteIndices { get; init; }
    public long Count { get; init; }
    public string? Replacement { get; set; }
    public SubstitutionStatus Status { get; set; }
    public double Score { get; set; } = 1;
    public string? Note { get; set; }
    public IReadOnlyList<MatchCandidate> Candidates { get; set; } = [];

    public bool NeedsReview => Status == SubstitutionStatus.NoEquivalent;
    public bool Changed => Status is not (SubstitutionStatus.Kept or SubstitutionStatus.PropertiesAdjusted);
}

public sealed record ConversionSummary(long TotalBlocks, long Kept, long Replaced, long NoEquivalent, long Manual, int Types)
{
    public double ConvertedPercent => TotalBlocks == 0 ? 100 : 100.0 * (TotalBlocks - NoEquivalent) / TotalBlocks;
}

/// <summary>
/// Conversión de una construcción entre versiones de Minecraft. Independiente del formato de archivo.
/// Mantiene sin cambios todo lo que existe en la versión de destino, aplica renombrados oficiales,
/// reglas personalizadas y, para lo demás, el bloque visualmente más parecido de la misma familia.
/// Si ninguna alternativa alcanza la similitud mínima, el bloque se marca «sin equivalencia» y se
/// deja el original para que el usuario decida: nunca se sustituye en silencio.
/// </summary>
public sealed class VersionConversion
{
    private readonly BlockSimilarity _similarity;

    private VersionConversion(Schematic original, GameVersion source, GameVersion target, ConversionOptions options, BlockSimilarity similarity)
    {
        Original = original;
        Source = source;
        Target = target;
        Options = options;
        _similarity = similarity;
    }

    public Schematic Original { get; }
    public GameVersion Source { get; }
    public GameVersion Target { get; }
    public ConversionOptions Options { get; }
    public List<SubstitutionEntry> Entries { get; } = new();
    public Schematic Converted { get; private set; } = null!;

    /// <summary>Propiedades que solo existen desde 1.13 y se eliminan al convertir a versiones legacy.</summary>
    private static readonly HashSet<string> ModernOnlyProperties = ["waterlogged"];

    public static VersionConversion Run(Schematic original, GameVersion source, GameVersion target, BlockDatabase db,
        ConversionOptions? options = null, CancellationToken ct = default)
    {
        var conversion = new VersionConversion(original, source, target, options ?? new ConversionOptions(), new BlockSimilarity(db));
        conversion._schema = db.Schema(target); // si se ha generado (BlockDatabase.EnsureSchema)
        conversion.Analyze(ct);
        conversion.Rebuild();
        return conversion;
    }

    private void Analyze(CancellationToken ct)
    {
        var counts = Original.Blocks.CountUsage(Original.Palette.Count, ct);
        var groups = Enumerable.Range(0, Original.Palette.Count)
            .Where(i => counts[i] > 0 && !Original.Palette[i].IsEmpty)
            .GroupBy(i => Original.Palette[i].Name);

        foreach (var g in groups)
        {
            ct.ThrowIfCancellationRequested();
            var name = g.Key;
            var entry = new SubstitutionEntry
            {
                Original = name,
                Shape = BlockShape.Classify(name),
                PaletteIndices = g.ToList(),
                Count = g.Sum(i => counts[i]),
            };
            Resolve(entry);
            Entries.Add(entry);
        }
        Entries.Sort((a, b) => b.Count.CompareTo(a.Count));
    }

    private void Resolve(SubstitutionEntry e)
    {
        var name = e.Original;
        var normalized = BlockRenames.Normalize(name);

        if (Target.Contains(normalized))
        {
            e.Replacement = normalized;
            e.Status = normalized != name ? SubstitutionStatus.Renamed
                : Target.IsLegacy && HasModernOnlyProperties(e) ? SubstitutionStatus.PropertiesAdjusted
                : SubstitutionStatus.Kept;
            if (e.Status == SubstitutionStatus.PropertiesAdjusted) e.Note = "Se quita «waterlogged» (no existe antes de 1.13).";

            // Catálogo oficial de la versión de destino: propiedades que el bloque no tiene en ella
            // (p. ej. «powered» de las cabezas no existe en 1.20.1) o valores no válidos.
            if (_schema is not null)
            {
                var changes = new SortedSet<string>(StringComparer.Ordinal);
                foreach (var i in e.PaletteIndices)
                    _schema.Sanitize(new BlockState(normalized, Original.Palette[i].Properties), changes);
                if (changes.Count > 0)
                {
                    if (e.Status == SubstitutionStatus.Kept) e.Status = SubstitutionStatus.PropertiesAdjusted;
                    e.Note = $"Ajustado al catálogo oficial de {Target.Id}: {string.Join(", ", changes)}.";
                }
            }
            return;
        }

        if (Options.Rules?.Lookup(name) is { } ruled)
        {
            if (Target.Contains(ruled))
            {
                e.Replacement = ruled;
                e.Status = SubstitutionStatus.Rule;
                e.Score = _similarity.Score(name, ruled)?.Score ?? 1;
                e.Note = "Regla personalizada";
                e.Candidates = _similarity.FindCandidates(name, Target);
                return;
            }
            e.Note = $"La regla {Short(name)} → {Short(ruled)} no se aplica: {Short(ruled)} no existe en {Target.Id}.";
        }

        e.Candidates = _similarity.FindCandidates(name, Target);
        var best = e.Candidates.FirstOrDefault();
        if (best is not null && best.Score >= Options.MinSimilarity)
        {
            e.Replacement = best.Name;
            e.Status = SubstitutionStatus.Replaced;
            e.Score = best.Score;
            e.Note ??= $"Similitud {best.Percent} % (ΔE {best.DeltaE:0.0})";
        }
        else
        {
            e.Replacement = null;
            e.Status = SubstitutionStatus.NoEquivalent;
            e.Score = best?.Score ?? 0;
            e.Note ??= best is null
                ? e.Shape is ShapeClass.Functional or ShapeClass.Other or ShapeClass.Technical
                    ? $"No existe en {Target.Id} ningún bloque con la misma forma o función."
                    : $"No hay bloques de la familia «{e.Shape}» en {Target.Id}."
                : $"La mejor opción ({Short(best.Name)}, {best.Percent} %) no alcanza el mínimo de {Options.MinSimilarity:P0}.";
        }
    }

    private bool HasModernOnlyProperties(SubstitutionEntry e) =>
        e.PaletteIndices.Any(i => Original.Palette[i].Properties.Keys.Any(ModernOnlyProperties.Contains));

    /// <summary>Cambia manualmente el sustituto de un tipo de bloque y regenera la construcción convertida.</summary>
    public void SetReplacement(SubstitutionEntry entry, string replacement)
    {
        if (!Target.Contains(replacement))
            throw new InvalidOperationException($"{replacement} no existe en {Target.Id}.");
        entry.Replacement = replacement;
        entry.Status = replacement == entry.Original ? SubstitutionStatus.Kept : SubstitutionStatus.Manual;
        entry.Score = _similarity.Score(entry.Original, replacement)?.Score ?? 0;
        entry.Note = "Elegido manualmente";
        Rebuild();
    }

    /// <summary>Vuelve a la propuesta automática para un tipo de bloque.</summary>
    public void ResetEntry(SubstitutionEntry entry)
    {
        entry.Note = null;
        entry.Score = 1;
        Resolve(entry);
        Rebuild();
    }

    private readonly Dictionary<Int3, BlockState> _blockOverrides = new();

    /// <summary>Bloques editados a mano sobre la construcción convertida (desde el editor 3D).</summary>
    public int BlockOverrideCount => _blockOverrides.Count;

    /// <summary>Ediciones manuales bloque a bloque sobre la construcción convertida (para guardarlas en el proyecto).</summary>
    public IReadOnlyDictionary<Int3, BlockState> BlockOverrides => _blockOverrides;

    /// <summary>
    /// Registra una edición manual de un bloque concreto de la construcción convertida. Se vuelve a aplicar
    /// cada vez que se regenera (al cambiar una sustitución o regla), para no perder las correcciones.
    /// </summary>
    public void SetBlockOverride(Int3 position, BlockState state) => _blockOverrides[position] = state;

    private readonly Dictionary<Int3, BlockEntityData?> _entityOverrides = new();

    /// <summary>Contenido de cofres, carteles… editado a mano en la construcción convertida (null = sin entidad en esa posición).</summary>
    public IReadOnlyDictionary<Int3, BlockEntityData?> EntityOverrides => _entityOverrides;

    /// <summary>
    /// Como <see cref="SetBlockOverride(Int3, BlockState)"/>, guardando también la entidad de bloque que queda en esa
    /// posición: así un cofre pegado o un cartel cambiado en la vista convertida no se pierde al regenerarla.
    /// </summary>
    public void SetBlockOverride(Int3 position, BlockState state, BlockEntityData? entity)
    {
        _blockOverrides[position] = state;
        _entityOverrides[position] = entity is null ? null : entity with { Position = position };
    }

    /// <summary>Regenera la construcción convertida a partir de las decisiones actuales.</summary>
    public void Rebuild()
    {
        var replacements = new BlockState[Original.Palette.Count];
        for (int i = 0; i < replacements.Length; i++) replacements[i] = Original.Palette[i];

        foreach (var e in Entries)
        {
            if (e.Replacement is null) continue; // sin equivalencia: se mantiene el original, marcado para revisión
            bool sameFamily = BlockShape.Classify(e.Replacement) == e.Shape;
            foreach (var i in e.PaletteIndices)
            {
                var original = Original.Palette[i];
                replacements[i] = e.Replacement == BlockRenames.Normalize(original.Name)
                    ? (_schema?.Sanitize(new BlockState(e.Replacement, original.Properties)) ?? TransferState(original, e.Replacement, true))
                    : TransferState(original, e.Replacement, sameFamily);
            }
        }
        Converted = Original.WithPalette(replacements);
        foreach (var (p, state) in _blockOverrides) Converted.SetBlock(p.X, p.Y, p.Z, state);
        if (_entityOverrides.Count > 0)
        {
            Converted.BlockEntities.RemoveAll(b => _entityOverrides.ContainsKey(b.Position));
            foreach (var e in _entityOverrides.Values) if (e is not null) Converted.BlockEntities.Add(e);
        }
        Converted.DataVersion = Target.DataVersion;
        Converted.VersionHint = Target.IsLegacy ? $"{Target.Id} (IDs numéricos legacy)" : null;
    }

    /// <summary>Nuevo estado con las propiedades del original que tienen sentido en el bloque de destino.</summary>
    public BlockState TransferState(BlockState original, string replacement) =>
        TransferState(original, replacement, BlockShape.Classify(replacement) == BlockShape.Classify(original.Name));

    private BlockState TransferState(BlockState original, string replacement, bool sameFamily)
    {
        IEnumerable<KeyValuePair<string, string>> props;
        if (replacement == original.Name) props = original.Properties;
        else if (!sameFamily) props = [];
        else
        {
            // Solo las propiedades que el bloque de destino tiene de verdad (según sus blockstates):
            // p. ej. «axis» de la pizarra profunda no pasa a unos ladrillos agrietados.
            var shape = BlockShape.Classify(replacement);
            // El catálogo oficial manda si existe: los blockstates de los modelos no mencionan las propiedades que no
            // cambian el aspecto («persistent» y «distance» de las hojas), y sin él las hojas sustituidas perdían
            // «persistent=true» y se caían solas en el juego.
            var official = _schema?.Properties.GetValueOrDefault(replacement);
            props = original.Properties.Where(p => official is not null ? official.ContainsKey(p.Key)
                : p.Key == "waterlogged"
                    ? shape is not (ShapeClass.FullBlock or ShapeClass.Transparent or ShapeClass.Falling)
                    : _similarity.Database.HasProperty(replacement, p.Key) ?? true);
        }
        if (Target.IsLegacy) props = props.Where(p => !ModernOnlyProperties.Contains(p.Key));
        var state = new BlockState(replacement, props);
        // Lo que el original no aporta toma el valor por defecto del juego (mismo criterio que el pincel del editor).
        return _schema is null ? state : _schema.WithDefaults(_schema.Sanitize(state));
    }

    private BlockSchema? _schema;

    /// <summary>Índice de paleta de la construcción convertida → entrada de sustitución (para colorear la comparación).</summary>
    public SubstitutionEntry? EntryForOriginalPalette(int index) =>
        Entries.FirstOrDefault(e => e.PaletteIndices.Contains(index));

    public ConversionSummary Summary()
    {
        long total = Entries.Sum(e => e.Count);
        long kept = Entries.Where(e => e.Status is SubstitutionStatus.Kept or SubstitutionStatus.PropertiesAdjusted or SubstitutionStatus.Renamed).Sum(e => e.Count);
        long noEq = Entries.Where(e => e.Status == SubstitutionStatus.NoEquivalent).Sum(e => e.Count);
        long manual = Entries.Where(e => e.Status == SubstitutionStatus.Manual).Sum(e => e.Count);
        return new ConversionSummary(total, kept, total - kept - noEq, noEq, manual, Entries.Count);
    }

    private static string Short(string name) => name.Contains(':') ? name[(name.IndexOf(':') + 1)..] : name;
}
