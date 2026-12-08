using System.Numerics;

namespace FishMemories;

internal sealed record PlaqueMount(float X, float Y, float Z, float RightX, float RightZ, float Width = .65f, float Height = .24f)
{
    internal const float MinWidth = .30f, MaxWidth = 1.35f, MinHeight = .10f, MaxHeight = .62f;
    internal const float MaxVerticalOffset = 1.20f;
    public float VerticalOffset { get; init; }
    internal const float MaxHorizontalOffset = 1.20f;
    public float HorizontalOffset { get; init; }
    internal const float MaxDepthOffset = .75f;
    public float DepthOffset { get; init; }
    // Positive depth follows the face normal, toward the viewer who placed it.
    public Vector3 Center() => new(X + RightX * HorizontalOffset - RightZ * DepthOffset,
        Y + VerticalOffset, Z + RightZ * HorizontalOffset + RightX * DepthOffset);

    public bool IsValid() => VerticalOffset is >= -MaxVerticalOffset and <= MaxVerticalOffset &&
        HorizontalOffset is >= -MaxHorizontalOffset and <= MaxHorizontalOffset &&
        DepthOffset is >= -MaxDepthOffset and <= MaxDepthOffset && Finite(Center()) && float.IsFinite(RightX) && float.IsFinite(RightZ) &&
        MathF.Abs(RightX * RightX + RightZ * RightZ - 1) < .02f &&
        Width is >= MinWidth and <= MaxWidth && Height is >= MinHeight and <= MaxHeight;

    internal static bool TryFit(Vector3 hit, Vector3 left, Vector3 right, Vector3 top, Vector3 bottom,
        out PlaqueMount? mount)
    {
        mount = null;
        if (!Finite(hit) || !Finite(left) || !Finite(right) || !Finite(top) || !Finite(bottom)) return false;
        var across = right - left;
        var up = top - bottom;
        var cross = Vector3.Cross(across, up);
        if (cross.LengthSquared() < 1e-10f || up.Y <= 0 ||
            Vector3.DistanceSquared(left, hit) > .16f || Vector3.DistanceSquared(right, hit) > .16f ||
            Vector3.DistanceSquared(top, hit) > .16f || Vector3.DistanceSquared(bottom, hit) > .16f)
            return false;
        var normal = Vector3.Normalize(cross);
        if (MathF.Abs(normal.Y) > .18f ||
            MathF.Abs(Vector3.Dot(hit - left, normal)) > .012f ||
            MathF.Abs(Vector3.Dot(top - left, normal)) > .012f)
            return false;
        // A vertical, level plaque with the face toward the side used to place it.
        var tangent = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, normal));
        var center = hit + Vector3.Cross(tangent, Vector3.UnitY) * .012f;
        mount = new(center.X, center.Y, center.Z, tangent.X, tangent.Z);
        return true;
    }

    internal void Corners(Span<Vector3> corners)
    {
        var center = Center();
        var across = new Vector3(RightX, 0, RightZ) * (Width * .5f);
        var up = Vector3.UnitY * (Height * .5f);
        corners[0] = center - across + up;
        corners[1] = center + across + up;
        corners[2] = center + across - up;
        corners[3] = center - across - up;
    }

    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}

// Maps the flat plaque artwork to its four projected world corners.
internal readonly record struct PlaqueProjection(Vector2 Origin, Vector2 U, Vector2 V, float G, float H)
{
    internal Vector2 Map(float u, float v) => (Origin + U * u + V * v) / (1 + G * u + H * v);

    internal static bool TryCreate(ReadOnlySpan<Vector2> q, out PlaqueProjection projection)
    {
        projection = default;
        for (var i = 0; i < 4; i++)
        {
            if (!float.IsFinite(q[i].X) || !float.IsFinite(q[i].Y)) return false;
            var edge = q[(i + 1) % 4] - q[i];
            var next = q[(i + 2) % 4] - q[(i + 1) % 4];
            // Non-positive winding means the back of the sign (or edge-on).
            if (Cross(edge, next) < 2) return false;
        }
        var a = q[1] - q[2];
        var b = q[3] - q[2];
        var sum = q[0] - q[1] + q[2] - q[3];
        var det = Cross(a, b);
        var g = Cross(sum, b) / det;
        var h = Cross(a, sum) / det;
        if (1 + g < .1f || 1 + h < .1f || 1 + g + h < .1f) return false;
        projection = new(q[0], q[1] * (1 + g) - q[0], q[3] * (1 + h) - q[0], g, h);
        return true;
    }

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
}
