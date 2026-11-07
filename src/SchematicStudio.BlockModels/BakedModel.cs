using System.Numerics;

namespace SchematicStudio.BlockModels;

/// <summary>Caras de un bloque, en el mismo orden que usa el mallador: oeste, este, abajo, arriba, norte, sur.</summary>
public enum Face : byte { West, East, Down, Up, North, South }

public static class Faces
{
    public static readonly (int X, int Y, int Z)[] Normals =
        [(-1, 0, 0), (1, 0, 0), (0, -1, 0), (0, 1, 0), (0, 0, -1), (0, 0, 1)];

    public static Face FromName(string name) => name switch
    {
        "west" => Face.West,
        "east" => Face.East,
        "down" or "bottom" => Face.Down,
        "up" or "top" => Face.Up,
        "north" => Face.North,
        _ => Face.South,
    };

    public static Face FromVector(Vector3 v)
    {
        float ax = MathF.Abs(v.X), ay = MathF.Abs(v.Y), az = MathF.Abs(v.Z);
        if (ax >= ay && ax >= az) return v.X < 0 ? Face.West : Face.East;
        if (ay >= az) return v.Y < 0 ? Face.Down : Face.Up;
        return v.Z < 0 ? Face.North : Face.South;
    }

    public static Vector3 ToVector(Face f)
    {
        var (x, y, z) = Normals[(int)f];
        return new Vector3(x, y, z);
    }
}

/// <summary>Cómo se dibuja una textura: opaca, recortada (píxeles totalmente transparentes) o translúcida.</summary>
public enum TextureKind : byte { Solid, Cutout, Translucent }

/// <summary>
/// Cara ya preparada de un modelo: 4 vértices en coordenadas de bloque (0–1), coordenadas de textura
/// dentro de su tesela del atlas (0–1), tesela, cara que la oculta (si la hay), sombreado y tinte.
/// </summary>
public sealed class BakedQuad
{
    public required Vector3[] Positions { get; init; }
    public required Vector2[] Uvs { get; init; }
    public required int Tile { get; init; }
    /// <summary>Si el vecino en esta dirección es opaco, la cara no se ve (null = siempre visible).</summary>
    public Face? CullFace { get; init; }
    /// <summary>Orientación de la cara (para el sombreado y para unir caras iguales).</summary>
    public required Face Normal { get; init; }
    public bool Shade { get; init; } = true;
    /// <summary>Color multiplicador 0xRRGGBB (tinte de bioma, redstone…); 0xFFFFFF = sin tinte.</summary>
    public uint Tint { get; init; } = 0xFFFFFF;
    public TextureKind Kind { get; init; }
    /// <summary>Cara completa de un cubo sin girar: se puede unir con sus vecinas iguales (mallado voraz).</summary>
    public bool Mergeable { get; init; }
}

/// <summary>Modelo completo de un estado de bloque.</summary>
public sealed class BakedModel
{
    public required IReadOnlyList<BakedQuad> Quads { get; init; }
    /// <summary>Cubo completo y opaco: oculta las caras de sus vecinos.</summary>
    public bool Occludes { get; init; }
    /// <summary>Entre dos bloques iguales (cristal, agua, hojas) no se dibuja la cara compartida.</summary>
    public bool CullsSameBlock { get; init; }
    public required string BlockName { get; init; }
}
