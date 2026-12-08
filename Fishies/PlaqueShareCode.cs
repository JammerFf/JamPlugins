using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FishMemories;

// No character names, giver names, private notes, file paths, or executable content.
internal sealed record SharedPlaque(int Version, string Title, string[] Lines, AquariumAnchor Placement);

internal static class PlaqueShareCode
{
    internal const int MaxCodeChars = 6144;
    private const string Prefix = "FISH1:";
    private static readonly JsonSerializerOptions Options = new()
    {
        MaxDepth = 8,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    internal static SharedPlaque FromVisible(string title, string[] visibleLines, AquariumAnchor placement)
    {
        var safePlacement = placement;
        if (placement.Mount is { } mount)
        {
            // Share the actual location, not the owner's old floating fallback.
            var p = mount.Center();
            safePlacement = new(placement.Territory, placement.House, placement.Room, p.X, p.Y, p.Z)
            {
                BrightnessPercent = placement.BrightnessPercent,
                Mount = mount with
                {
                    X = p.X, Y = p.Y, Z = p.Z, HorizontalOffset = 0, VerticalOffset = 0, DepthOffset = 0,
                },
            };
        }
        return new(1, title, visibleLines.Take(3).ToArray(), safePlacement);
    }

    internal static bool TryEncode(SharedPlaque plaque, out string code)
    {
        code = "";
        if (!IsValid(plaque)) return false;
        code = Prefix + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(plaque, Options));
        if (code.Length <= MaxCodeChars) return true;
        code = "";
        return false;
    }

    internal static bool TryDecode(string code, out SharedPlaque? plaque)
    {
        plaque = null;
        if (code.Length > MaxCodeChars) return false;
        code = code.Trim();
        if (!code.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        try
        {
            var bytes = Convert.FromBase64String(code[Prefix.Length..]);
            var decoded = JsonSerializer.Deserialize<SharedPlaque>(bytes, Options);
            if (!IsValid(decoded)) return false;
            plaque = decoded;
            return true;
        }
        catch (Exception ex) when (ex is FormatException or JsonException) { return false; }
    }

    private static bool IsValid(SharedPlaque? plaque) =>
        plaque is { Version: 1, Lines: { Length: >= 1 and <= 3 }, Placement: { } position } &&
        SafeLine(plaque.Title, 192) && plaque.Lines.All(line => SafeLine(line, 128)) &&
        position.IsValid() && Bounded(position.Position()) &&
        (position.Mount is null || Bounded(position.Mount.Center()));

    private static bool SafeLine(string? line, int limit) =>
        !string.IsNullOrWhiteSpace(line) && line.Length <= limit && !line.Any(char.IsControl);

    private static bool Bounded(Vector3 p) =>
        MathF.Abs(p.X) <= 10000 && MathF.Abs(p.Y) <= 10000 && MathF.Abs(p.Z) <= 10000;
}
