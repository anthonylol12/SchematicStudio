using SchematicStudio.Core.Model;

namespace SchematicStudio.BlockEditor;

/// <summary>
/// Conjunto de bloques seleccionados de una construcción (solo posiciones con bloque, no aire).
/// Se guarda como índices lineales para ocupar poca memoria incluso con selecciones grandes.
/// </summary>
public sealed class Selection
{
    private readonly HashSet<int> _indices = new();

    public Selection(int width, int height, int length)
    {
        Width = width;
        Height = height;
        Length = length;
    }

    public int Width { get; }
    public int Height { get; }
    public int Length { get; }
    public int Count => _indices.Count;
    public bool IsEmpty => _indices.Count == 0;

    /// <summary>Último bloque añadido con un clic (el que se muestra en «Propiedades del bloque»).</summary>
    public Int3? Primary { get; private set; }

    public event Action? Changed;

    private int Index(Int3 p) => (p.Y * Length + p.Z) * Width + p.X;
    private Int3 Position(int i) => new(i % Width, i / Width / Length, i / Width % Length);
    private bool Inside(Int3 p) => p.X >= 0 && p.Y >= 0 && p.Z >= 0 && p.X < Width && p.Y < Height && p.Z < Length;

    public bool Contains(Int3 p) => Inside(p) && _indices.Contains(Index(p));

    public IEnumerable<Int3> Positions => _indices.Select(Position);

    public void Clear()
    {
        if (_indices.Count == 0 && Primary is null) return;
        _indices.Clear();
        Primary = null;
        Changed?.Invoke();
    }

    /// <summary>Selecciona solo este bloque.</summary>
    public void SelectSingle(Int3 p)
    {
        _indices.Clear();
        if (Inside(p)) _indices.Add(Index(p));
        Primary = p;
        Changed?.Invoke();
    }

    /// <summary>Añade o quita el bloque (Ctrl+clic).</summary>
    public void Toggle(Int3 p)
    {
        if (!Inside(p)) return;
        if (!_indices.Remove(Index(p))) { _indices.Add(Index(p)); Primary = p; }
        else if (Primary == p) Primary = _indices.Count > 0 ? Position(_indices.First()) : null;
        Changed?.Invoke();
    }

    public void AddRange(IEnumerable<Int3> positions, bool replace)
    {
        if (replace) _indices.Clear();
        foreach (var p in positions) if (Inside(p)) _indices.Add(Index(p));
        Changed?.Invoke();
    }

    /// <summary>Todos los bloques (no vacíos) dentro de la caja entre dos esquinas, ambas incluidas.</summary>
    public void SelectBox(Schematic s, Int3 a, Int3 b, bool add)
    {
        if (!add) _indices.Clear();
        var (min, max) = Box(a, b);
        for (int y = min.Y; y <= max.Y; y++)
        for (int z = min.Z; z <= max.Z; z++)
        for (int x = min.X; x <= max.X; x++)
            if (!s.GetBlock(x, y, z).IsEmpty) _indices.Add(s.IndexOf(x, y, z));
        Primary = b;
        Changed?.Invoke();
    }

    /// <summary>Todos los bloques de la construcción que cumplen la condición (p. ej. mismo tipo).</summary>
    public void SelectWhere(Schematic s, Func<BlockState, bool> predicate, bool add)
    {
        if (!add) _indices.Clear();
        var matching = new HashSet<int>();
        for (int i = 0; i < s.Palette.Count; i++)
            if (!s.Palette[i].IsEmpty && predicate(s.Palette[i])) matching.Add(i);
        foreach (var p in s.Blocks.Find(matching.Contains)) _indices.Add(s.IndexOf(p.X, p.Y, p.Z));
        Changed?.Invoke();
    }

    /// <summary>Caja que envuelve la selección (null si está vacía).</summary>
    public (Int3 Min, Int3 Max)? Bounds()
    {
        if (_indices.Count == 0) return null;
        int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue, maxZ = int.MinValue;
        foreach (var p in Positions)
        {
            minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y); minZ = Math.Min(minZ, p.Z);
            maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y); maxZ = Math.Max(maxZ, p.Z);
        }
        return (new Int3(minX, minY, minZ), new Int3(maxX, maxY, maxZ));
    }

    /// <summary>Quita de la selección las posiciones que ya no tienen bloque (tras borrar o deshacer).</summary>
    public void RemoveEmpty(Schematic s)
    {
        int before = _indices.Count;
        _indices.RemoveWhere(i => s.GetBlock(i % Width, i / Width / Length, i / Width % Length).IsEmpty);
        if (_indices.Count != before) Changed?.Invoke();
    }

    public static (Int3 Min, Int3 Max) Box(Int3 a, Int3 b) =>
        (new Int3(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z)),
         new Int3(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z)));
}
