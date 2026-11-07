using SchematicStudio.Core.Model;
using SchematicStudio.Core.Nbt;

namespace SchematicStudio.SchematicReader;

internal static class NbtHelpers
{
    /// <summary>Lee un estado de bloque con el formato {Name, Properties{...}} (Litematica / estructuras).</summary>
    public static BlockState ReadPaletteState(NbtCompound entry)
    {
        // Hasta 26.2: {Name, Properties}; desde 26.3: {id, properties}.
        var name = entry.TryGetString("Name") ?? entry.TryGetString("id")
                   ?? throw new NbtFormatException("Entrada de paleta sin 'Name' ni 'id'.");
        if ((!entry.TryGet<NbtCompound>("Properties", out var props) && !entry.TryGet<NbtCompound>("properties", out props)) || props.Count == 0)
            return new BlockState(name);
        var list = new List<KeyValuePair<string, string>>();
        foreach (var (k, v) in props)
        {
            var value = v switch
            {
                NbtString s => s.Value,
                _ when NbtTag.TryGetInteger(v, out var l) => l.ToString(System.Globalization.CultureInfo.InvariantCulture),
                _ => throw new NbtFormatException($"Propiedad '{k}' de '{name}' con tipo no admitido ({v.TagType})."),
            };
            list.Add(new(k, value));
        }
        return new BlockState(name, list);
    }

    public static Int3 ReadInt3(NbtTag? tag, string what)
    {
        switch (tag)
        {
            case NbtIntArray a when a.Value.Length >= 3:
                return new Int3(a.Value[0], a.Value[1], a.Value[2]);
            case NbtList l when l.Count >= 3 && l.ElementType == NbtTagType.Int:
                return new Int3(((NbtInt)l[0]).Value, ((NbtInt)l[1]).Value, ((NbtInt)l[2]).Value);
            case NbtCompound c when c.Contains("x") && c.Contains("y") && c.Contains("z"):
                return new Int3(c.GetInt("x"), c.GetInt("y"), c.GetInt("z"));
            default:
                throw new NbtFormatException($"Posición '{what}' no válida o ausente.");
        }
    }

    public static Double3? TryReadDouble3(NbtTag? tag)
    {
        if (tag is NbtList l && l.Count >= 3 &&
            NbtTag.TryGetFloating(l[0], out var x) && NbtTag.TryGetFloating(l[1], out var y) && NbtTag.TryGetFloating(l[2], out var z))
            return new Double3(x, y, z);
        if (tag is NbtIntArray a && a.Value.Length >= 3) return new Double3(a.Value[0], a.Value[1], a.Value[2]);
        return null;
    }

    /// <summary>Copia superficial de un compuesto omitiendo ciertas claves.</summary>
    public static NbtCompound CopyWithout(NbtCompound source, params string[] excluded)
    {
        var copy = new NbtCompound();
        foreach (var (k, v) in source)
            if (!excluded.Contains(k, StringComparer.Ordinal)) copy[k] = v;
        return copy;
    }
}
