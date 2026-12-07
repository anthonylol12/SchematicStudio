using SchematicStudio.Core.Model;

namespace SchematicStudio.BlockEditor;

/// <summary>Cambio de un bloque. Se guardan los estados (no índices de paleta) para que el historial
/// siga siendo válido aunque la construcción se regenere con otra paleta (p. ej. al recalcular una conversión).</summary>
public readonly record struct BlockChange(Int3 Position, BlockState Old, BlockState New, BlockEntityData? OldEntity = null, BlockEntityData? NewEntity = null);

/// <summary>Una operación del historial (deshacer/rehacer).</summary>
public sealed class EditOperation(string description, IReadOnlyList<BlockChange> changes, DateTime? time = null)
{
    public string Description { get; } = description;
    public IReadOnlyList<BlockChange> Changes { get; } = changes;
    public DateTime Time { get; } = time ?? DateTime.Now;
    // «(1 bloque)» en singular; el número de bloques solo aparece aquí (antes «Pegar 1 bloques (1 bloques)»).
    public override string ToString() => $"{Time:HH:mm:ss}  {Description} ({Changes.Count:N0} {(Changes.Count == 1 ? "bloque" : "bloques")})";
}

/// <summary>Bloques copiados (con sus datos de cofre, cartel...), con posiciones relativas a la esquina mínima.</summary>
public sealed class BlockClipboard(Int3 size, IReadOnlyList<(Int3 Offset, BlockState State, BlockEntityData? Entity)> blocks)
{
    public Int3 Size { get; } = size;
    public IReadOnlyList<(Int3 Offset, BlockState State, BlockEntityData? Entity)> Blocks { get; } = blocks;

    public static BlockClipboard? From(Schematic s, IEnumerable<Int3> positions)
    {
        var entities = s.BlockEntities.GroupBy(b => b.Position).ToDictionary(g => g.Key, g => g.First());
        var list = positions.Select(p => (p, s.GetBlock(p.X, p.Y, p.Z))).Where(b => !b.Item2.IsEmpty).ToList();
        if (list.Count == 0) return null;
        var min = new Int3(list.Min(b => b.p.X), list.Min(b => b.p.Y), list.Min(b => b.p.Z));
        var max = new Int3(list.Max(b => b.p.X), list.Max(b => b.p.Y), list.Max(b => b.p.Z));
        return new BlockClipboard(max - min + new Int3(1, 1, 1),
            list.Select(b => (b.p - min, b.Item2, entities.GetValueOrDefault(b.p))).ToList());
    }
}

/// <summary>
/// Edición de una construcción con historial de deshacer/rehacer. Trabaja sobre la construcción que
/// devuelve <paramref name="target"/> en cada momento (puede cambiar de instancia, como la convertida).
/// </summary>
public sealed class EditSession(Func<Schematic?> target)
{
    private readonly Stack<EditOperation> _undo = new();
    private readonly Stack<EditOperation> _redo = new();

    /// <summary>Se dispara tras aplicar, deshacer o rehacer, con los cambios en el sentido aplicado.</summary>
    public event Action<EditOperation, IReadOnlyList<BlockChange>>? Applied;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Historial, del más antiguo al más reciente.</summary>
    public IReadOnlyList<EditOperation> History => _undo.Reverse().ToList();
    public EditOperation? NextRedo => _redo.Count > 0 ? _redo.Peek() : null;

    /// <summary>Número de posiciones distintas modificadas manualmente (para las estadísticas).</summary>
    public int ModifiedPositions => _undo.SelectMany(o => o.Changes).Select(c => c.Position).Distinct().Count();

    /// <summary>Operaciones que se pueden rehacer, de la siguiente a la última.</summary>
    public IReadOnlyList<EditOperation> RedoStack => _redo.ToList();

    /// <summary>
    /// Restaura un historial guardado (p. ej. en un proyecto). Las operaciones deben corresponder al estado actual
    /// de la construcción: <paramref name="undoOldestFirst"/> ya aplicadas y <paramref name="redoNextFirst"/> deshechas.
    /// </summary>
    public void Restore(IEnumerable<EditOperation> undoOldestFirst, IEnumerable<EditOperation> redoNextFirst)
    {
        Reset();
        foreach (var op in undoOldestFirst) _undo.Push(op);
        foreach (var op in redoNextFirst.Reverse()) _redo.Push(op);
    }

    public void Reset()
    {
        _undo.Clear();
        _redo.Clear();
    }

    /// <summary>Aplica un conjunto de cambios como una operación. Devuelve null si nada cambia.</summary>
    public EditOperation? Apply(string description, IEnumerable<(Int3 Position, BlockState State)> edits) =>
        Apply(description, edits.Select(e => (e.Position, e.State, (BlockEntityData?)null, false)));

    /// <summary>
    /// Igual que <see cref="Apply(string, IEnumerable{ValueTuple{Int3, BlockState}})"/>, con datos de entidad de bloque.
    /// Si <c>SetEntity</c> es false, se conservan los datos existentes cuando el tipo de bloque no cambia
    /// (p. ej. girar un cofre) y se eliminan si cambia (un cofre convertido en piedra pierde su contenido).
    /// </summary>
    public EditOperation? Apply(string description, IEnumerable<(Int3 Position, BlockState State, BlockEntityData? Entity, bool SetEntity)> edits)
    {
        var s = target();
        if (s is null) return null;
        var entities = s.BlockEntities.GroupBy(b => b.Position).ToDictionary(g => g.Key, g => g.First());
        var changes = new List<BlockChange>();
        var seen = new HashSet<Int3>();
        foreach (var (p, state, entity, setEntity) in edits)
        {
            if (!s.Contains(p.X, p.Y, p.Z) || !seen.Add(p)) continue;
            var old = s.GetBlock(p.X, p.Y, p.Z);
            var oldEntity = entities.GetValueOrDefault(p);
            var newEntity = setEntity ? (entity is null ? null : entity with { Position = p })
                : old.Name == state.Name ? oldEntity : null;
            if (old == state && oldEntity == newEntity) continue;
            changes.Add(new BlockChange(p, old, state, oldEntity, newEntity));
        }
        if (changes.Count == 0) return null;
        Write(s, changes);
        var op = new EditOperation(description, changes);
        _undo.Push(op);
        _redo.Clear();
        Applied?.Invoke(op, changes);
        return op;
    }

    public EditOperation? Undo()
    {
        var s = target();
        if (s is null || _undo.Count == 0) return null;
        var op = _undo.Pop();
        var reversed = op.Changes.Select(c => new BlockChange(c.Position, c.New, c.Old, c.NewEntity, c.OldEntity)).Reverse().ToList();
        Write(s, reversed);
        _redo.Push(op);
        Applied?.Invoke(op, reversed);
        return op;
    }

    public EditOperation? Redo()
    {
        var s = target();
        if (s is null || _redo.Count == 0) return null;
        var op = _redo.Pop();
        Write(s, op.Changes);
        _undo.Push(op);
        Applied?.Invoke(op, op.Changes);
        return op;
    }

    // ------------------------------------------------------------------ operaciones habituales

    /// <summary>Sustituye cada bloque por el resultado de <paramref name="map"/> (que puede conservar propiedades).</summary>
    public EditOperation? Replace(IEnumerable<Int3> positions, Func<BlockState, BlockState> map, string description)
    {
        var s = target();
        if (s is null) return null;
        return Apply(description, positions.Select(p => (p, map(s.GetBlock(p.X, p.Y, p.Z)))));
    }

    public EditOperation? Delete(IEnumerable<Int3> positions) =>
        Apply("Borrar", positions.Select(p => (p, BlockState.Air)));

    /// <summary>Pega el portapapeles con su esquina mínima en <paramref name="at"/>. Lo que cae fuera se omite.</summary>
    public EditOperation? Paste(BlockClipboard clipboard, Int3 at, out int clipped) =>
        PasteAs("Pegar", clipboard, at, out clipped);

    private EditOperation? PasteAs(string description, BlockClipboard clipboard, Int3 at, out int clipped)
    {
        var s = target();
        clipped = 0;
        if (s is null) return null;
        var edits = new List<(Int3, BlockState, BlockEntityData?, bool)>();
        foreach (var (offset, state, entity) in clipboard.Blocks)
        {
            var p = at + offset;
            if (s.Contains(p.X, p.Y, p.Z)) edits.Add((p, state, entity, true));
            else clipped++;
        }
        return Apply(description, edits);
    }

    /// <summary>Copia los bloques desplazados (duplicar una sección). Lo que cae fuera se omite.</summary>
    public EditOperation? Duplicate(IEnumerable<Int3> positions, Int3 offset, out int clipped)
    {
        var s = target();
        clipped = 0;
        if (s is null) return null;
        var clip = BlockClipboard.From(s, positions);
        if (clip is null) return null;
        var source = positions.Where(p => !s.GetBlock(p.X, p.Y, p.Z).IsEmpty).ToList();
        var min = new Int3(source.Min(p => p.X), source.Min(p => p.Y), source.Min(p => p.Z));
        // El nombre se da al crear la operación: el historial se refresca en cuanto se aplica.
        return PasteAs($"Duplicar ({offset})", clip, min + offset, out clipped);
    }

    /// <summary>Escribe los bloques y actualiza las entidades de bloque de las posiciones cambiadas.</summary>
    private static void Write(Schematic s, IReadOnlyList<BlockChange> changes)
    {
        var touched = new HashSet<Int3>();
        foreach (var c in changes)
        {
            s.SetBlock(c.Position.X, c.Position.Y, c.Position.Z, c.New);
            if (c.OldEntity != c.NewEntity) touched.Add(c.Position);
        }
        if (touched.Count == 0) return;
        s.BlockEntities.RemoveAll(b => touched.Contains(b.Position));
        foreach (var c in changes)
            if (touched.Contains(c.Position) && c.NewEntity is { } e) s.BlockEntities.Add(e);
    }
}
