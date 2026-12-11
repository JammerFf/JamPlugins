using System.Diagnostics;
using System.Text.RegularExpressions;

namespace JTweaks.Housing;

public sealed record RoomMatesEntry
{
    public bool Enabled { get; init; } = true;
    public string Pattern { get; init; } = "";
    public int Property { get; init; }
}

internal sealed class RoomMatesRule
{
    internal const int MaxPatternLength = 256;
    internal const int MaxRules = 32;

    internal static List<RoomMatesEntry> LoadEntries(List<RoomMatesEntry>? saved, string? legacyPattern, int legacyProperty)
    {
        if (saved is not null)
            return saved.Where(entry => entry is not null && Create(entry.Pattern, (Property)entry.Property) is not null)
                .Take(MaxRules).ToList();
        return Create(legacyPattern, (Property)legacyProperty) is null
            ? [] : [new() { Pattern = legacyPattern!, Property = legacyProperty }];
    }

    internal static RoomMatesRule[] CompileEnabled(IEnumerable<RoomMatesEntry> entries) =>
        entries.Where(entry => entry.Enabled)
            .Select(entry => Create(entry.Pattern, (Property)entry.Property))
            .OfType<RoomMatesRule>().ToArray();

    internal static Request? FirstMatch(IReadOnlyList<RoomMatesRule> rules, bool incomingTell, string text)
    {
        if (!incomingTell || string.IsNullOrWhiteSpace(text)) return null;
        var started = Stopwatch.GetTimestamp();
        foreach (var rule in rules)
        {
            // Bound the amount of time several slow patterns spend on a single tell.
            if (Stopwatch.GetElapsedTime(started).TotalMilliseconds >= 25) return null;
            if (rule.Match(true, text) is { } result) return result;
        }
        return null;
    }
    private readonly Regex regex;
    private readonly Property property;

    private RoomMatesRule(Regex regex, Property property) => (this.regex, this.property) = (regex, property);

    internal static RoomMatesRule? Create(string? pattern, Property property)
    {
        if (string.IsNullOrWhiteSpace(pattern) || pattern.Length > MaxPatternLength || !Enum.IsDefined(property))
            return null;
        try { return new(new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(15)), property); }
        catch (ArgumentException) { return null; }
    }

    internal Request? Match(bool incomingTell, string text)
    {
        if (!incomingTell || string.IsNullOrWhiteSpace(text)) return null;
        try { return regex.IsMatch(text) ? new(Route.Access, property, Intent.Toggle, TellTriggered: true) : null; }
        catch (RegexMatchTimeoutException) { return null; }
    }

    internal static string Command(Property property) => "/xivkit housing " + (property switch
    {
        Property.Chamber => "chamber",
        Property.Fc => "fc",
        Property.Private => "private",
        Property.Apartment => "apt",
        _ => throw new ArgumentOutOfRangeException(nameof(property)),
    });
}
