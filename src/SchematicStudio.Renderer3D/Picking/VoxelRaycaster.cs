using System.Numerics;
using SchematicStudio.Core.Model;

namespace SchematicStudio.Renderer3D.Picking;

public readonly record struct VoxelHit(Int3 Block, Int3 Normal, float Distance);

/// <summary>Selección de bloques mediante recorrido de la cuadrícula (Amanatides &amp; Woo).</summary>
public static class VoxelRaycaster
{
    public static VoxelHit? Raycast(Vector3 origin, Vector3 direction, int width, int height, int length,
        Func<int, int, int, bool> isSolid, float maxDistance = 100000f)
    {
        if (direction.LengthSquared() < 1e-12f) return null;
        direction = Vector3.Normalize(direction);

        // Intersección con la caja delimitadora [0, tamaño].
        float tMin = 0f, tMax = maxDistance;
        int entryAxis = -1;
        Span<float> o = [origin.X, origin.Y, origin.Z];
        Span<float> d = [direction.X, direction.Y, direction.Z];
        Span<float> size = [width, height, length];
        for (int a = 0; a < 3; a++)
        {
            if (MathF.Abs(d[a]) < 1e-9f)
            {
                if (o[a] < 0 || o[a] > size[a]) return null;
                continue;
            }
            float t1 = (0 - o[a]) / d[a];
            float t2 = (size[a] - o[a]) / d[a];
            if (t1 > t2) (t1, t2) = (t2, t1);
            if (t1 > tMin) { tMin = t1; entryAxis = a; }
            tMax = MathF.Min(tMax, t2);
            if (tMin > tMax) return null;
        }

        var p = origin + direction * (tMin + 1e-4f);
        int x = Math.Clamp((int)MathF.Floor(p.X), 0, width - 1);
        int y = Math.Clamp((int)MathF.Floor(p.Y), 0, height - 1);
        int z = Math.Clamp((int)MathF.Floor(p.Z), 0, length - 1);

        int stepX = Math.Sign(direction.X), stepY = Math.Sign(direction.Y), stepZ = Math.Sign(direction.Z);
        float tDeltaX = stepX != 0 ? MathF.Abs(1f / direction.X) : float.PositiveInfinity;
        float tDeltaY = stepY != 0 ? MathF.Abs(1f / direction.Y) : float.PositiveInfinity;
        float tDeltaZ = stepZ != 0 ? MathF.Abs(1f / direction.Z) : float.PositiveInfinity;
        float tMaxX = stepX != 0 ? ((stepX > 0 ? x + 1 : x) - origin.X) / direction.X : float.PositiveInfinity;
        float tMaxY = stepY != 0 ? ((stepY > 0 ? y + 1 : y) - origin.Y) / direction.Y : float.PositiveInfinity;
        float tMaxZ = stepZ != 0 ? ((stepZ > 0 ? z + 1 : z) - origin.Z) / direction.Z : float.PositiveInfinity;

        var normal = entryAxis switch
        {
            0 => new Int3(-stepX, 0, 0),
            1 => new Int3(0, -stepY, 0),
            2 => new Int3(0, 0, -stepZ),
            _ => Int3.Zero, // el origen está dentro de la caja
        };
        float t = tMin;

        while (true)
        {
            if (isSolid(x, y, z)) return new VoxelHit(new Int3(x, y, z), normal, t);

            if (tMaxX < tMaxY && tMaxX < tMaxZ)
            {
                x += stepX; t = tMaxX; tMaxX += tDeltaX; normal = new Int3(-stepX, 0, 0);
            }
            else if (tMaxY < tMaxZ)
            {
                y += stepY; t = tMaxY; tMaxY += tDeltaY; normal = new Int3(0, -stepY, 0);
            }
            else
            {
                z += stepZ; t = tMaxZ; tMaxZ += tDeltaZ; normal = new Int3(0, 0, -stepZ);
            }

            if (x < 0 || y < 0 || z < 0 || x >= width || y >= height || z >= length || t > maxDistance) return null;
        }
    }
}
