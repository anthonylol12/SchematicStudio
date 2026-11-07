namespace SchematicStudio.Core.Model;

/// <summary>Coordenada entera de bloque (X = este, Y = altura, Z = sur).</summary>
public readonly record struct Int3(int X, int Y, int Z)
{
    public static readonly Int3 Zero = new(0, 0, 0);

    public static Int3 operator +(Int3 a, Int3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static Int3 operator -(Int3 a, Int3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    public static Int3 Min(Int3 a, Int3 b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));
    public static Int3 Max(Int3 a, Int3 b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));

    public override string ToString() => $"{X}, {Y}, {Z}";
}

/// <summary>Posición decimal (entidades).</summary>
public readonly record struct Double3(double X, double Y, double Z)
{
    public override string ToString() => FormattableString.Invariant($"{X:0.###}, {Y:0.###}, {Z:0.###}");
}
