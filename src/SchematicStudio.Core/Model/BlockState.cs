using System.Collections.ObjectModel;
using System.Text;

namespace SchematicStudio.Core.Model;

/// <summary>
/// Estado de bloque inmutable al estilo de Minecraft 1.13+: identificador con espacio de nombres
/// y propiedades ordenadas, p. ej. <c>minecraft:oak_stairs[facing=north,half=top]</c>.
/// </summary>
public sealed class BlockState : IEquatable<BlockState>
{
    // Debe declararse antes que Air/StructureVoid: los inicializadores estáticos se ejecutan en orden.
    private static readonly IReadOnlyDictionary<string, string> NoProperties =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string>());

    public static readonly BlockState Air = new("minecraft:air");
    public static readonly BlockState StructureVoid = new("minecraft:structure_void");

    private readonly string _key;

    public BlockState(string name, IEnumerable<KeyValuePair<string, string>>? properties = null)
    {
        Name = NormalizeName(name);
        if (properties is null)
        {
            Properties = NoProperties;
        }
        else
        {
            var sorted = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var (k, v) in properties)
            {
                if (string.IsNullOrWhiteSpace(k)) throw new FormatException("Nombre de propiedad vacío.");
                sorted[k.Trim()] = v.Trim();
            }
            Properties = sorted.Count == 0 ? NoProperties : new ReadOnlyDictionary<string, string>(sorted);
        }
        _key = BuildKey();
    }

    /// <summary>Identificador completo, p. ej. <c>minecraft:stone</c>.</summary>
    public string Name { get; }

    public IReadOnlyDictionary<string, string> Properties { get; }

    public string Namespace => Name[..Name.IndexOf(':')];

    /// <summary>Identificador sin espacio de nombres, p. ej. <c>stone</c>.</summary>
    public string Path => Name[(Name.IndexOf(':') + 1)..];

    public bool IsAir => Name is "minecraft:air" or "minecraft:cave_air" or "minecraft:void_air";

    /// <summary>Aire o vacío de estructura: posiciones que no contienen un bloque real.</summary>
    public bool IsEmpty => IsAir || Name == "minecraft:structure_void";

    public BlockState With(string property, string value)
    {
        var props = new Dictionary<string, string>(Properties) { [property] = value };
        return new BlockState(Name, props);
    }

    public static string NormalizeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new FormatException("El identificador de bloque está vacío.");
        name = name.Trim().ToLowerInvariant();
        return name.Contains(':') ? name : "minecraft:" + name;
    }

    /// <summary>Analiza una cadena de estado de bloque (formato de comandos / paleta de Sponge).</summary>
    public static BlockState Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new FormatException("Estado de bloque vacío.");
        text = text.Trim();
        int open = text.IndexOf('[');
        if (open < 0) return new BlockState(text);
        if (!text.EndsWith(']')) throw new FormatException($"Estado de bloque mal formado: '{text}'.");

        var name = text[..open];
        var body = text[(open + 1)..^1];
        var props = new List<KeyValuePair<string, string>>();
        if (body.Length > 0)
        {
            foreach (var part in body.Split(','))
            {
                int eq = part.IndexOf('=');
                if (eq <= 0) throw new FormatException($"Propiedad mal formada '{part}' en '{text}'.");
                props.Add(new(part[..eq], part[(eq + 1)..]));
            }
        }
        return new BlockState(name, props);
    }

    private string BuildKey()
    {
        if (Properties.Count == 0) return Name;
        var sb = new StringBuilder(Name).Append('[');
        bool first = true;
        foreach (var (k, v) in Properties)
        {
            if (!first) sb.Append(',');
            sb.Append(k).Append('=').Append(v);
            first = false;
        }
        return sb.Append(']').ToString();
    }

    public override string ToString() => _key;
    public bool Equals(BlockState? other) => other is not null && string.Equals(_key, other._key, StringComparison.Ordinal);
    public override bool Equals(object? obj) => obj is BlockState other && Equals(other);
    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(_key);
    public static bool operator ==(BlockState? a, BlockState? b) => a?.Equals(b) ?? b is null;
    public static bool operator !=(BlockState? a, BlockState? b) => !(a == b);
}
