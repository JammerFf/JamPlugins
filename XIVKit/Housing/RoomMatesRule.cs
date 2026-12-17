using System.Diagnostics;
using System.Text.RegularExpressions;

namespace JTweaks.Housing;

public sealed record RoomMatesEntry
{
    public bool Enabled { get; init; } = true;
    public string Pattern { get; init; } = "";
    public int Property { get; init; }
    public bool SharedTrigger { get; init; }
}

internal sealed class RoomMatesRule
{
    internal const int MaxPatternLength = 256;
    internal const int MaxRules = 32;

    internal static List<RoomMatesEntry> LoadEntries(List<RoomMatesEntry>? saved, string? legacyPattern, int legacyProperty)
    {
        if (saved is not null)
            return saved.Where(entry => entry is not null && Create(entry.Pattern, (Property)entry.Property, entry.SharedTrigger) is not null)
                .Take(MaxRules).ToList();
        return Create(legacyPattern, (Property)legacyProperty) is null
            ? [] : [new() { Pattern = legacyPattern!, Property = legacyProperty }];
    }

    internal static RoomMatesRule[] CompileEnabled(IEnumerable<RoomMatesEntry> entries) =>
        entries.Where(entry => entry.Enabled)
            .Select(entry => Create(entry.Pattern, (Property)entry.Property, entry.SharedTrigger))
            .OfType<RoomMatesRule>().ToArray();

    internal static Request? FirstMatch(IReadOnlyList<RoomMatesRule> rules, bool incomingTell, string text) =>
        FirstMatch(rules, incomingTell, text, quietSharedTriggers: false)?.Request;

    internal readonly record struct TellMatch(Request Request, bool HideOriginal);

    internal static TellMatch? FirstMatch(IReadOnlyList<RoomMatesRule> rules, bool incomingTell, string text, bool quietSharedTriggers)
    {
        if (!incomingTell || string.IsNullOrWhiteSpace(text)) return null;
        var started = Stopwatch.GetTimestamp();
        foreach (var rule in rules)
        {
            // Bound the amount of time several slow patterns spend on a single tell.
            if (Stopwatch.GetElapsedTime(started).TotalMilliseconds >= 25) return null;
            if (rule.Match(true, text) is { } result)
            {
                // Don't hide matching legacy regex tells: a broad pattern could match real conversation.
                return new(result, quietSharedTriggers && rule.triggerWord is not null);
            }
        }
        return null;
    }
    // Outgoing confirms are a display event only: never run a room action or evaluate a regex here.
    internal static bool ShouldQuietOutgoing(bool quietEnabled, IReadOnlyList<RoomMatesRule> receivingRules,
        GuestTell? sharedRemote, string text) =>
        ShouldQuietOutgoingForRemotes(quietEnabled, receivingRules,
            sharedRemote is null ? [] : GuestRemoteProfiles.SharedTells([new() { Shared = sharedRemote }]), text);

    internal static bool ShouldQuietOutgoingForRemotes(bool quietEnabled, IReadOnlyList<RoomMatesRule> receivingRules,
        IReadOnlyList<GuestTell> sharedRemotes, string text)
    {
        if (!quietEnabled || string.IsNullOrEmpty(text)) return false;
        foreach (var rule in receivingRules)
            if (rule.triggerWord is { } word && TriggerFamily.Match(word, text) is not null) return true;

        // A friend may use a different shared word than the one in our own receiving rules.
        return sharedRemotes.Any(remote => TriggerFamily.Match(remote.Trigger, text) is not null);
    }

    private readonly Regex? regex;
    private readonly string? triggerWord;
    private readonly Property property;

    private RoomMatesRule(Regex? regex, string? triggerWord, Property property) =>
        (this.regex, this.triggerWord, this.property) = (regex, triggerWord, property);

    internal static RoomMatesRule? Create(string? pattern, Property property, bool shared = false)
    {
        if (string.IsNullOrWhiteSpace(pattern) || pattern.Length > MaxPatternLength || !Enum.IsDefined(property))
            return null;
        if (shared)
            return TriggerFamily.IsWord(pattern) ? new(null, pattern, property) : null;
        try { return new(new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(15)), null, property); }
        catch (ArgumentException) { return null; }
    }

    internal Request? Match(bool incomingTell, string text)
    {
        if (!incomingTell || string.IsNullOrWhiteSpace(text)) return null;
        if (triggerWord is { } word)
        {
            var level = TriggerFamily.Match(word, text);
            return level switch
            {
                TriggerFamily.AccessToggle => new(Route.Access, property, Intent.Toggle, TellTriggered: true),
                >= Routes.FirstBrightnessLevel and <= Routes.LastBrightnessLevel => new(Route.Brightness, property, TellTriggered: true, BrightnessLevel: level),
                _ => null,
            };
        }
        try { return regex!.IsMatch(text) ? new(Route.Access, property, Intent.Toggle, TellTriggered: true) : null; }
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

internal static class TriggerFamily
{
    // The bare word still toggles guest access. A trailing zero is a brightness preset.
    internal const int AccessToggle = -1;
    internal const int MaxWordLength = 48;
    internal const string WordHint = "Use one word (letters, numbers, - or _), starting and ending with a letter.";

    internal static bool IsWord(string? word) =>
        word is { Length: >= 1 and <= MaxWordLength }
        && char.IsAsciiLetter(word[0]) && char.IsAsciiLetter(word[^1])
        && word.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    internal static string? ForLevel(string? word, int level) =>
        !IsWord(word) ? null : level == AccessToggle ? word : Routes.IsBrightnessLevel(level) ? word + (char)('0' + level) : null;

    internal static int? Match(string word, string text)
    {
        if (text.Equals(word, StringComparison.Ordinal)) return AccessToggle;
        if (text.Length != word.Length + 1 || !text.StartsWith(word, StringComparison.Ordinal)) return null;
        var level = text[^1] - '0';
        return Routes.IsBrightnessLevel(level) ? level : null;
    }
}
