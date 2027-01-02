using System.Numerics;

namespace JTweaks.Housing;

// Persist only locally in the plugin configuration. Bind the route to a character
// and the exact indoor instance recorded by that character.
public sealed class SavedBedRoute
{
    public ulong OwnedRoomId { get; set; }
    public ulong IndoorRoomId { get; set; }
    public uint Territory { get; set; }
    public List<BedWaypoint> Points { get; set; } = new();
    public const int MaxPoints = 32;

    internal bool CanRun(ulong ownedRoomId) =>
        ownedRoomId != 0 && OwnedRoomId == ownedRoomId && IndoorRoomId != 0 && Territory != 0 &&
        Points is { Count: > 0 and <= MaxPoints } && Points.All(point => point.IsValid);

    internal bool MatchesRoom(ulong ownedRoomId, ulong indoorRoomId, uint territory) =>
        ownedRoomId != 0 && OwnedRoomId == ownedRoomId && IndoorRoomId != 0 &&
        IndoorRoomId == indoorRoomId && Territory != 0 && Territory == territory;
}

public readonly record struct BedWaypoint(float X, float Y, float Z)
{
    internal bool IsValid => float.IsFinite(X) && float.IsFinite(Y) && float.IsFinite(Z);
    internal Vector3 Position => new(X, Y, Z);
    internal static BedWaypoint From(Vector3 value) => new(value.X, value.Y, value.Z);
    internal static bool Near(Vector3 actual, Vector3 target) =>
        Vector3.DistanceSquared(actual, target) <= 0.85f * 0.85f;
}
