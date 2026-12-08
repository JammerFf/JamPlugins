using System.Numerics;

namespace FishMemories;

internal static class PlaqueLayout
{
    internal static Vector2 Snap(Vector2 point) => new(MathF.Round(point.X), MathF.Round(point.Y));

    // Keep tiny projection fluctuations from toggling between adjacent pixels.
    internal static Vector2 Stabilize(Vector2 point, Vector2? previous) =>
        previous is { } p ? new(
            MathF.Abs(point.X - p.X) <= .8f ? p.X : MathF.Round(point.X),
            MathF.Abs(point.Y - p.Y) <= .8f ? p.Y : MathF.Round(point.Y)) : Snap(point);

    // ImGui uses packed ABGR color. Dim RGB but preserve opacity.
    internal static uint DimColor(uint color, int percent)
    {
        var scale = (uint)Math.Clamp(percent, AquariumAnchor.MinBrightness, AquariumAnchor.DefaultBrightness);
        return (color & 0xff000000u) |
            (((color & 0xffu) * scale + 50u) / 100u) |
            (((((color >> 8) & 0xffu) * scale + 50u) / 100u) << 8) |
            (((((color >> 16) & 0xffu) * scale + 50u) / 100u) << 16);
    }

    internal static float CenteredLineX(float pixelCenter, float textWidth) =>
        pixelCenter - MathF.Round(textWidth * .5f);
}
