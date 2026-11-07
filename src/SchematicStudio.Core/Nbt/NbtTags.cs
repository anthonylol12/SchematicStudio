using System.Collections;

namespace SchematicStudio.Core.Nbt;

/// <summary>Tipos de etiqueta NBT tal y como los define el formato de Minecraft (Java Edition).</summary>
public enum NbtTagType : byte
{
    End = 0,
    Byte = 1,
    Short = 2,
    Int = 3,
    Long = 4,
    Float = 5,
    Double = 6,
    ByteArray = 7,
    String = 8,
    List = 9,
    Compound = 10,
    IntArray = 11,
    LongArray = 12,
}

public sealed class NbtFormatException(string message) : Exception(message);

public abstract class NbtTag
{
    public abstract NbtTagType TagType { get; }

    /// <summary>Devuelve el valor entero de una etiqueta numérica (Byte, Short, Int o Long).</summary>
    public static bool TryGetInteger(NbtTag tag, out long value)
    {
        switch (tag)
        {
            case NbtByte b: value = b.Value; return true;
            case NbtShort s: value = s.Value; return true;
            case NbtInt i: value = i.Value; return true;
            case NbtLong l: value = l.Value; return true;
            default: value = 0; return false;
        }
    }

    public static bool TryGetFloating(NbtTag tag, out double value)
    {
        switch (tag)
        {
            case NbtFloat f: value = f.Value; return true;
            case NbtDouble d: value = d.Value; return true;
            default:
                if (TryGetInteger(tag, out var l)) { value = l; return true; }
                value = 0; return false;
        }
    }
}

public sealed class NbtByte(sbyte value) : NbtTag
{
    public sbyte Value { get; set; } = value;
    public override NbtTagType TagType => NbtTagType.Byte;
}

public sealed class NbtShort(short value) : NbtTag
{
    public short Value { get; set; } = value;
    public override NbtTagType TagType => NbtTagType.Short;
}

public sealed class NbtInt(int value) : NbtTag
{
    public int Value { get; set; } = value;
    public override NbtTagType TagType => NbtTagType.Int;
}

public sealed class NbtLong(long value) : NbtTag
{
    public long Value { get; set; } = value;
    public override NbtTagType TagType => NbtTagType.Long;
}

public sealed class NbtFloat(float value) : NbtTag
{
    public float Value { get; set; } = value;
    public override NbtTagType TagType => NbtTagType.Float;
}

public sealed class NbtDouble(double value) : NbtTag
{
    public double Value { get; set; } = value;
    public override NbtTagType TagType => NbtTagType.Double;
}

public sealed class NbtByteArray(byte[] value) : NbtTag
{
    public byte[] Value { get; set; } = value;
    public override NbtTagType TagType => NbtTagType.ByteArray;
}

public sealed class NbtString(string value) : NbtTag
{
    public string Value { get; set; } = value;
    public override NbtTagType TagType => NbtTagType.String;
}

public sealed class NbtIntArray(int[] value) : NbtTag
{
    public int[] Value { get; set; } = value;
    public override NbtTagType TagType => NbtTagType.IntArray;
}

public sealed class NbtLongArray(long[] value) : NbtTag
{
    public long[] Value { get; set; } = value;
    public override NbtTagType TagType => NbtTagType.LongArray;
}

/// <summary>Lista NBT homogénea: todos los elementos deben ser del mismo tipo.</summary>
public sealed class NbtList : NbtTag, IEnumerable<NbtTag>
{
    private readonly List<NbtTag> _items = new();

    public NbtList(NbtTagType elementType = NbtTagType.End) => ElementType = elementType;

    public NbtList(NbtTagType elementType, IEnumerable<NbtTag> items) : this(elementType)
    {
        foreach (var item in items) Add(item);
    }

    public NbtTagType ElementType { get; private set; }
    public override NbtTagType TagType => NbtTagType.List;
    public int Count => _items.Count;
    public NbtTag this[int index] => _items[index];

    public void Add(NbtTag tag)
    {
        if (ElementType == NbtTagType.End) ElementType = tag.TagType;
        else if (tag.TagType != ElementType)
            throw new NbtFormatException($"La lista NBT es de tipo {ElementType} y no admite {tag.TagType}.");
        _items.Add(tag);
    }

    public IEnumerable<T> OfTagType<T>() where T : NbtTag => _items.OfType<T>();

    public IEnumerator<NbtTag> GetEnumerator() => _items.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Compuesto NBT: conjunto de etiquetas con nombre. Conserva el orden de inserción.</summary>
public sealed class NbtCompound : NbtTag, IEnumerable<KeyValuePair<string, NbtTag>>
{
    private readonly Dictionary<string, NbtTag> _tags = new(StringComparer.Ordinal);

    public override NbtTagType TagType => NbtTagType.Compound;
    public int Count => _tags.Count;
    public IEnumerable<string> Names => _tags.Keys;

    public NbtTag? this[string name]
    {
        get => _tags.GetValueOrDefault(name);
        set
        {
            if (value is null) _tags.Remove(name);
            else _tags[name] = value;
        }
    }

    public bool Contains(string name) => _tags.ContainsKey(name);
    public bool Remove(string name) => _tags.Remove(name);

    public bool TryGet<T>(string name, out T tag) where T : NbtTag
    {
        if (_tags.TryGetValue(name, out var t) && t is T typed)
        {
            tag = typed;
            return true;
        }
        tag = null!;
        return false;
    }

    public T Get<T>(string name) where T : NbtTag
    {
        if (!_tags.TryGetValue(name, out var t))
            throw new NbtFormatException($"Falta la etiqueta obligatoria '{name}'.");
        if (t is not T typed)
            throw new NbtFormatException($"La etiqueta '{name}' es {t.TagType}, se esperaba {typeof(T).Name}.");
        return typed;
    }

    /// <summary>Lee un entero aceptando cualquier tipo numérico entero.</summary>
    public int GetInt(string name)
    {
        var tag = this[name] ?? throw new NbtFormatException($"Falta la etiqueta obligatoria '{name}'.");
        if (!TryGetInteger(tag, out var v))
            throw new NbtFormatException($"La etiqueta '{name}' no es numérica ({tag.TagType}).");
        return checked((int)v);
    }

    public int? TryGetInt(string name)
    {
        var tag = this[name];
        return tag is not null && TryGetInteger(tag, out var v) ? (int)v : null;
    }

    /// <summary>Lee un tamaño almacenado como Short sin signo (Width/Height/Length de los esquemas).</summary>
    public int GetUnsignedShort(string name)
    {
        var tag = this[name] ?? throw new NbtFormatException($"Falta la etiqueta obligatoria '{name}'.");
        return tag switch
        {
            NbtShort s => s.Value & 0xFFFF,
            _ when TryGetInteger(tag, out var v) => checked((int)v),
            _ => throw new NbtFormatException($"La etiqueta '{name}' no es numérica ({tag.TagType})."),
        };
    }

    public string? TryGetString(string name) => TryGet<NbtString>(name, out var s) ? s.Value : null;

    public IEnumerator<KeyValuePair<string, NbtTag>> GetEnumerator() => _tags.GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Documento NBT completo: compuesto raíz con su nombre.</summary>
public sealed record NbtDocument(string RootName, NbtCompound Root, NbtCompression Compression = NbtCompression.GZip);

public enum NbtCompression
{
    None,
    GZip,
    ZLib,
}
