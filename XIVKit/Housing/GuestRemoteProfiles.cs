namespace JTweaks.Housing;

public sealed class GuestRemoteProfile
{
    public string Name { get; set; } = "";
    public Dictionary<GuestButton, GuestTell> Tells { get; set; } = new();
    public bool UseShared { get; set; } = true;
    public GuestTell? Shared { get; set; }
}

internal static class GuestRemoteProfiles
{
    internal const int MaxNameLength = TriggerFamily.MaxWordLength;
    internal const int MaxRemotes = 32;
    internal const string NameHint = "Use one name with letters, numbers, - or _, starting with a letter or number.";

    internal static bool IsName(string? name) =>
        name is { Length: >= 1 and <= MaxNameLength }
        && char.IsAsciiLetterOrDigit(name[0])
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    internal static GuestRemoteProfile? Find(IEnumerable<GuestRemoteProfile> remotes, string name) =>
        remotes.FirstOrDefault(remote => string.Equals(remote.Name, name, StringComparison.OrdinalIgnoreCase));

    internal static bool NameAvailable(IEnumerable<GuestRemoteProfile> remotes, string name, GuestRemoteProfile? editing = null) =>
        IsName(name) && !remotes.Any(remote => !ReferenceEquals(remote, editing) &&
            string.Equals(remote.Name, name, StringComparison.OrdinalIgnoreCase));

    internal static List<GuestRemoteProfile> Load(List<GuestRemoteProfile>? saved,
        Dictionary<GuestButton, GuestTell>? legacyTells, bool legacyUseShared, GuestTell? legacyShared)
    {
        if (saved is not null)
        {
            foreach (var remote in saved)
                if (remote is not null) remote.Tells ??= new();
            return saved.OfType<GuestRemoteProfile>().ToList();
        }

        if (legacyShared is null && (legacyTells is null || legacyTells.Count == 0)) return [];
        var name = legacyUseShared && IsName(legacyShared?.Trigger) ? legacyShared!.Trigger : "Default";
        return [new()
        {
            Name = name,
            Tells = legacyTells is null ? new() : new(legacyTells),
            UseShared = legacyUseShared,
            Shared = legacyShared,
        }];
    }

    internal static GuestTell[] SharedTells(IEnumerable<GuestRemoteProfile> remotes) =>
        remotes.Where(remote => remote.UseShared)
            .Select(remote => remote.Shared)
            .OfType<GuestTell>()
            .Where(tell => TriggerFamily.IsWord(tell.Trigger) && GuestTellCommand.TryBuild(tell, out _, out _))
            .ToArray();
}
