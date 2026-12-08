using System.Numerics;

namespace FishMemories;

internal sealed record AquariumAnchor(uint Territory, ulong House, short Room, float X, float Y, float Z)
{
    public PlaqueMount? Mount { get; init; }
    internal const int MinBrightness = 20;
    internal const int DefaultBrightness = 100;
    public int BrightnessPercent { get; init; } = DefaultBrightness;
    internal const float ViewDistance = 5f;
    public Vector3 Position() => new(X, Y, Z);

    public bool MatchesRoom(uint territory, ulong house, short room) =>
        Territory == territory && House == house && Room == room;

    public bool IsValid() => Territory != 0 && House != 0 && Room is > 0 and < 1023 &&
        BrightnessPercent is >= MinBrightness and <= DefaultBrightness && float.IsFinite(X) && float.IsFinite(Y) && float.IsFinite(Z) && (Mount is null || Mount.IsValid());

    public bool VisibleFrom(uint territory, ulong house, short room, Vector3 viewer) =>
        IsValid() && Territory == territory && House == house && Room == room &&
        Vector3.DistanceSquared(Mount?.Center() ?? Position(), viewer) <= ViewDistance * ViewDistance;
}
