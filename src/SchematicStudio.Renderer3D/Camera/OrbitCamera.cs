using System.Numerics;

namespace SchematicStudio.Renderer3D.Camera;

public enum ViewPreset
{
    Front,
    Back,
    Left,
    Right,
    Top,
    Bottom,
    Isometric,
}

/// <summary>
/// Cámara orbital (estilo Blockbench/Blender): gira alrededor de un punto objetivo.
/// Convenciones de Minecraft: +X este, +Y arriba, +Z sur. La vista frontal mira desde el sur.
/// </summary>
public sealed class OrbitCamera
{
    private const float MaxPitch = 89.5f * MathF.PI / 180f;

    public Vector3 Target { get; set; }
    public float Yaw { get; set; }
    public float Pitch { get; set; }
    public float Distance { get; set; } = 30;
    public float FieldOfView { get; set; } = 45f * MathF.PI / 180f;

    public Vector3 Position => Target + Distance * Direction;

    /// <summary>Vector unitario desde el objetivo hacia la cámara.</summary>
    public Vector3 Direction => new(
        MathF.Cos(Pitch) * MathF.Sin(Yaw),
        MathF.Sin(Pitch),
        MathF.Cos(Pitch) * MathF.Cos(Yaw));

    public Matrix4x4 View => Matrix4x4.CreateLookAt(Position, Target, Vector3.UnitY);

    public Matrix4x4 Projection(float aspect)
    {
        float near = MathF.Max(0.05f, Distance * 0.002f);
        float far = Distance * 10f + 2000f;
        return Matrix4x4.CreatePerspectiveFieldOfView(FieldOfView, MathF.Max(aspect, 0.01f), near, far);
    }

    public void Rotate(float deltaYaw, float deltaPitch)
    {
        Yaw = (Yaw + deltaYaw) % (MathF.PI * 2);
        Pitch = Math.Clamp(Pitch + deltaPitch, -MaxPitch, MaxPitch);
    }

    /// <summary>Desplaza el objetivo en el plano de la pantalla (píxeles).</summary>
    public void Pan(float dxPixels, float dyPixels, float viewportHeight)
    {
        float worldPerPixel = 2f * Distance * MathF.Tan(FieldOfView / 2f) / MathF.Max(viewportHeight, 1);
        var forward = Vector3.Normalize(-Direction);
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        var up = Vector3.Cross(right, forward);
        Target += (-dxPixels * right + dyPixels * up) * worldPerPixel;
    }

    public void Zoom(float factor) => Distance = Math.Clamp(Distance * factor, 0.5f, 20000f);

    /// <summary>Encuadra una caja (centra el objetivo y ajusta la distancia).</summary>
    public void Frame(Vector3 min, Vector3 max)
    {
        Target = (min + max) / 2f;
        float radius = MathF.Max(1f, Vector3.Distance(min, max) / 2f);
        Distance = radius / MathF.Sin(FieldOfView / 2f) * 1.05f;
    }

    public void SetView(ViewPreset preset)
    {
        (Yaw, Pitch) = preset switch
        {
            ViewPreset.Front => (0f, 0f),
            ViewPreset.Back => (MathF.PI, 0f),
            ViewPreset.Right => (MathF.PI / 2, 0f),
            ViewPreset.Left => (-MathF.PI / 2, 0f),
            ViewPreset.Top => (0f, MaxPitch),
            ViewPreset.Bottom => (0f, -MaxPitch),
            _ => (MathF.PI / 4, MathF.Atan(1 / MathF.Sqrt(2))), // isométrica (35,26°)
        };
    }

    /// <summary>Rayo en el mundo que pasa por un píxel de la vista.</summary>
    public (Vector3 Origin, Vector3 Direction) ScreenRay(float px, float py, float width, float height)
    {
        var viewProj = View * Projection(width / MathF.Max(height, 1));
        if (!Matrix4x4.Invert(viewProj, out var inv)) return (Position, -Direction);
        float x = 2f * px / width - 1f;
        float y = 1f - 2f * py / height;
        var near = Vector4.Transform(new Vector4(x, y, 0f, 1f), inv);
        var far = Vector4.Transform(new Vector4(x, y, 1f, 1f), inv);
        var n = new Vector3(near.X, near.Y, near.Z) / near.W;
        var f = new Vector3(far.X, far.Y, far.Z) / far.W;
        return (n, Vector3.Normalize(f - n));
    }
}
