using SchematicStudio.BlockEditor;
using SchematicStudio.Core.Model;
using SchematicStudio.Core.Nbt;

namespace SchematicStudio.ProjectManager;

/// <summary>
/// Historial de deshacer/rehacer del editor guardado en el proyecto (history.nbt). Se guarda en NBT para conservar
/// también el contenido de las entidades de bloque (cofres, carteles…) de cada cambio.
/// </summary>
public sealed record ProjectHistory(IReadOnlyList<EditOperation> Undo, IReadOnlyList<EditOperation> Redo)
{
    /// <summary>Límite de cambios guardados; si se supera, se descartan las operaciones más antiguas.</summary>
    public const int MaxChanges = 2_000_000;

    public static readonly ProjectHistory Empty = new([], []);

    public int OperationCount => Undo.Count + Redo.Count;

    /// <summary>Recorta las operaciones más antiguas si el historial es demasiado grande. Devuelve cuántas se quitan.</summary>
    public ProjectHistory Trim(out int dropped)
    {
        dropped = 0;
        long total = Undo.Sum(o => (long)o.Changes.Count) + Redo.Sum(o => (long)o.Changes.Count);
        var undo = Undo.ToList();
        while (total > MaxChanges && undo.Count > 0)
        {
            total -= undo[0].Changes.Count;
            undo.RemoveAt(0);
            dropped++;
        }
        return dropped == 0 ? this : this with { Undo = undo };
    }

    internal NbtCompound ToNbt() => new()
    {
        ["Version"] = new NbtInt(1),
        ["Undo"] = Ops(Undo),
        ["Redo"] = Ops(Redo),
    };

    private static NbtList Ops(IEnumerable<EditOperation> ops)
    {
        var list = new NbtList(NbtTagType.Compound);
        foreach (var op in ops)
        {
            var changes = new NbtList(NbtTagType.Compound);
            foreach (var c in op.Changes)
            {
                var tag = new NbtCompound
                {
                    ["Pos"] = new NbtIntArray([c.Position.X, c.Position.Y, c.Position.Z]),
                    ["Old"] = new NbtString(c.Old.ToString()),
                    ["New"] = new NbtString(c.New.ToString()),
                };
                if (c.OldEntity is { } oe) tag["OldEntity"] = Entity(oe);
                if (c.NewEntity is { } ne) tag["NewEntity"] = Entity(ne);
                changes.Add(tag);
            }
            list.Add(new NbtCompound
            {
                ["Description"] = new NbtString(op.Description),
                ["Time"] = new NbtLong(op.Time.ToBinary()),
                ["Changes"] = changes,
            });
        }
        return list;
    }

    private static NbtCompound Entity(BlockEntityData e) => new() { ["Id"] = new NbtString(e.Id), ["Data"] = e.Data };

    internal static ProjectHistory FromNbt(NbtCompound root)
    {
        return new ProjectHistory(Read(root, "Undo"), Read(root, "Redo"));

        static List<EditOperation> Read(NbtCompound root, string key)
        {
            var result = new List<EditOperation>();
            if (!root.TryGet<NbtList>(key, out var list)) return result;
            foreach (var item in list)
            {
                if (item is not NbtCompound op || !op.TryGet<NbtList>("Changes", out var changes)) continue;
                var parsed = new List<BlockChange>();
                foreach (var ct in changes)
                {
                    if (ct is not NbtCompound c || !c.TryGet<NbtIntArray>("Pos", out var pos) || pos.Value.Length < 3) continue;
                    var p = new Int3(pos.Value[0], pos.Value[1], pos.Value[2]);
                    parsed.Add(new BlockChange(p,
                        BlockState.Parse(c.TryGetString("Old") ?? "minecraft:air"),
                        BlockState.Parse(c.TryGetString("New") ?? "minecraft:air"),
                        EntityAt(c, "OldEntity", p), EntityAt(c, "NewEntity", p)));
                }
                var time = op.TryGet<NbtLong>("Time", out var t) ? DateTime.FromBinary(t.Value) : DateTime.Now;
                result.Add(new EditOperation(op.TryGetString("Description") ?? "Edición", parsed, time));
            }
            return result;
        }

        static BlockEntityData? EntityAt(NbtCompound c, string key, Int3 p) =>
            c.TryGet<NbtCompound>(key, out var e) && e.TryGetString("Id") is { } id && e.TryGet<NbtCompound>("Data", out var data)
                ? new BlockEntityData(p, id, data) : null;
    }
}
