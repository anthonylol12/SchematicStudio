using SchematicStudio.Core.Model;
using SchematicStudio.Core.Nbt;

namespace SchematicStudio.TransformEngine;

/// <summary>
/// Transformaciones geométricas de una construcción completa. Devuelven una construcción nueva (la original no se
/// modifica) con bloques, estados, entidades de bloque, entidades y punto de origen transformados.
/// La posición en el mundo del origen (WorldOrigin) no cambia: girar o reflejar se hace alrededor del origen.
/// </summary>
public static class SchematicTransform
{
    /// <summary>Gira en sentido horario (vista desde arriba) en pasos de 90°.</summary>
    public static Schematic Rotate(Schematic s, int quarterTurnsCw)
    {
        int k = ((quarterTurnsCw % 4) + 4) % 4;
        if (k == 0) return Copy(s, s.Width, s.Length, p => p, p => p, st => st, yaw => yaw);
        int w = s.Width, l = s.Length;
        bool swap = k % 2 == 1;
        Int3 Block(Int3 p) => k switch
        {
            1 => new Int3(l - 1 - p.Z, p.Y, p.X),
            2 => new Int3(w - 1 - p.X, p.Y, l - 1 - p.Z),
            _ => new Int3(p.Z, p.Y, w - 1 - p.X),
        };
        Double3 Point(Double3 p) => k switch
        {
            1 => new Double3(l - p.Z, p.Y, p.X),
            2 => new Double3(w - p.X, p.Y, l - p.Z),
            _ => new Double3(p.Z, p.Y, w - p.X),
        };
        return Copy(s, swap ? l : w, swap ? w : l, Block, Point, st => BlockStateTransform.Rotate(st, k), yaw => yaw + 90f * k);
    }

    /// <summary>Refleja en el eje indicado (X: este↔oeste; Z: norte↔sur).</summary>
    public static Schematic Mirror(Schematic s, MirrorAxis axis)
    {
        int w = s.Width, l = s.Length;
        Int3 Block(Int3 p) => axis == MirrorAxis.X ? new Int3(w - 1 - p.X, p.Y, p.Z) : new Int3(p.X, p.Y, l - 1 - p.Z);
        Double3 Point(Double3 p) => axis == MirrorAxis.X ? new Double3(w - p.X, p.Y, p.Z) : new Double3(p.X, p.Y, l - p.Z);
        return Copy(s, w, l, Block, Point, st => BlockStateTransform.Mirror(st, axis), yaw => axis == MirrorAxis.X ? -yaw : 180f - yaw);
    }

    /// <summary>Caja que contiene todos los bloques (sin aire ni posiciones vacías); null si no hay ninguno.</summary>
    public static (Int3 Min, Int3 Max)? BlockBounds(Schematic s)
    {
        var empty = Enumerable.Range(0, s.Palette.Count).Where(i => s.Palette[i].IsEmpty).ToHashSet();
        bool any = false;
        int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue, maxX = -1, maxY = -1, maxZ = -1;
        foreach (var p in s.Blocks.Find(v => !empty.Contains(v)))
        {
            any = true;
            minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y); minZ = Math.Min(minZ, p.Z);
            maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y); maxZ = Math.Max(maxZ, p.Z);
        }
        return any ? (new Int3(minX, minY, minZ), new Int3(maxX, maxY, maxZ)) : null;
    }

    /// <summary>Recorta el espacio vacío alrededor de los bloques. El origen se ajusta para que no se mueva en el mundo.</summary>
    public static Schematic Crop(Schematic s)
    {
        if (BlockBounds(s) is not { } b) return Copy(s, s.Width, s.Length, p => p, p => p, st => st, y => y);
        var size = b.Max - b.Min + new Int3(1, 1, 1);
        var result = Build(s, size.X, size.Y, size.Z, p => p - b.Min, st => st, inside: p =>
            p.X >= b.Min.X && p.Y >= b.Min.Y && p.Z >= b.Min.Z && p.X <= b.Max.X && p.Y <= b.Max.Y && p.Z <= b.Max.Z);
        result.Origin = s.Origin - b.Min;
        var shift = new Double3(b.Min.X, b.Min.Y, b.Min.Z);
        CopyEntities(s, result, p => p - b.Min, d => new Double3(d.X - shift.X, d.Y - shift.Y, d.Z - shift.Z), y => y,
            p => result.Contains(p.X, p.Y, p.Z));
        return result;
    }

    /// <summary>Altura (Y) del bloque más bajo, o 0 si no hay bloques.</summary>
    public static int LowestBlockY(Schematic s) => BlockBounds(s)?.Min.Y ?? 0;

    /// <summary>Origen en el centro de la base: centro en X/Z y a la altura del bloque más bajo.</summary>
    public static Int3 BottomCenter(Schematic s) => new(s.Width / 2, LowestBlockY(s), s.Length / 2);

    // ------------------------------------------------------------------ implementación

    private static Schematic Copy(Schematic s, int newW, int newL, Func<Int3, Int3> block, Func<Double3, Double3> point,
        Func<BlockState, BlockState> state, Func<float, float> yaw)
    {
        var result = Build(s, newW, s.Height, newL, block, state, inside: _ => true);
        result.Origin = block(s.Origin);
        CopyEntities(s, result, block, point, yaw, _ => true);
        return result;
    }

    private static Schematic Build(Schematic s, int w, int h, int l, Func<Int3, Int3> block, Func<BlockState, BlockState> state, Func<Int3, bool> inside)
    {
        var result = new Schematic(w, h, l)
        {
            WorldOrigin = s.WorldOrigin,
            DataVersion = s.DataVersion,
            VersionHint = s.VersionHint,
            SourceFormat = s.SourceFormat,
            SourcePath = s.SourcePath,
            Name = s.Name,
            Author = s.Author,
        };
        var map = new int[s.Palette.Count];
        for (int i = 0; i < map.Length; i++) map[i] = result.AddToPalette(state(s.Palette[i]));
        int def = s.Blocks.DefaultIndex;
        result.Blocks.DefaultIndex = map[def];
        foreach (var p in s.Blocks.Find(v => v != def))
        {
            if (!inside(p)) continue;
            var q = block(p);
            result.SetPaletteIndex(q.X, q.Y, q.Z, map[s.GetPaletteIndex(p.X, p.Y, p.Z)]);
        }
        result.Warnings.AddRange(s.Warnings);
        return result;
    }

    private static void CopyEntities(Schematic s, Schematic result, Func<Int3, Int3> block, Func<Double3, Double3> point,
        Func<float, float> yaw, Func<Int3, bool> keep)
    {
        foreach (var be in s.BlockEntities)
        {
            var q = block(be.Position);
            if (keep(q)) result.BlockEntities.Add(be with { Position = q });
        }
        foreach (var e in s.Entities)
        {
            var data = e.Data;
            if (data.TryGet<NbtList>("Rotation", out var rot) && rot.Count >= 1 && rot[0] is NbtFloat f)
            {
                data = Clone(data);
                var newRot = new NbtList(NbtTagType.Float);
                newRot.Add(new NbtFloat(Normalize(yaw(f.Value))));
                for (int i = 1; i < rot.Count; i++) newRot.Add(rot[i]);
                data["Rotation"] = newRot;
            }
            result.Entities.Add(e with { Position = point(e.Position), Data = data });
        }
    }

    private static float Normalize(float yaw) => ((yaw % 360f) + 360f) % 360f;

    private static NbtCompound Clone(NbtCompound c)
    {
        var copy = new NbtCompound();
        foreach (var (k, v) in c) copy[k] = v;
        return copy;
    }
}
