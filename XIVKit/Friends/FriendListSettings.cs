using System.Numerics;

namespace JTweaks.Friends;

public sealed class FriendListSettings
{
    public bool Enabled { get; set; }
    public bool BackgroundRefresh { get; set; } = true;
    public int IntervalMinutes { get; set; } = 10;
    public bool RefreshOnOpen { get; set; }
    public bool OnlineFirst { get; set; } = true;
    public int Sort { get; set; }
    public float OnlineR { get; set; } = .78f;
    public float OnlineG { get; set; } = .96f;
    public float OnlineB { get; set; } = .78f;
    public float OfflineR { get; set; } = .58f;
    public float OfflineG { get; set; } = .58f;
    public float OfflineB { get; set; } = .58f;
    public Dictionary<string, FriendDecoration> Decorations { get; set; } = new();
    public Dictionary<string, int> GroupOverrides { get; set; } = new();

    private static float Channel(float value, float fallback) =>
        float.IsFinite(value) ? Math.Clamp(value, 0, 1) : fallback;

    internal Vector3 DefaultColor(bool online) => online
        ? new(Channel(OnlineR, .78f), Channel(OnlineG, .96f), Channel(OnlineB, .78f))
        : new(Channel(OfflineR, .58f), Channel(OfflineG, .58f), Channel(OfflineB, .58f));

    internal void SetDefaultColor(bool online, Vector3 rgb)
    {
        if (online) { OnlineR = Channel(rgb.X, .78f); OnlineG = Channel(rgb.Y, .96f); OnlineB = Channel(rgb.Z, .78f); }
        else { OfflineR = Channel(rgb.X, .58f); OfflineG = Channel(rgb.Y, .58f); OfflineB = Channel(rgb.Z, .58f); }
    }

    internal void ResetColors()
    {
        SetDefaultColor(true, new(.78f, .96f, .78f));
        SetDefaultColor(false, new(.58f, .58f, .58f));
    }

    internal Vector4 NameColor(bool online, FriendDecoration? decor)
    {
        if (decor?.UseCustomColor != true) return new(DefaultColor(online), 1);
        var fallback = DefaultColor(online);
        return new(Channel(decor.R, fallback.X), Channel(decor.G, fallback.Y),
            Channel(decor.B, fallback.Z), online ? 1 : .6f);
    }

    internal int? LocalGroup(string key) =>
        GroupOverrides != null && GroupOverrides.TryGetValue(key, out int group) && group is >= 0 and <= 7
            ? group : null;

    internal int EffectiveGroup(string key, int gameGroup) => LocalGroup(key) ?? (gameGroup is >= 0 and <= 7 ? gameGroup : 0);

    // Keep the game symbol order, but place ungrouped friends after every assigned group.
    internal static int GroupSortKey(int group) => group is >= 1 and <= 7 ? group : 8;

    internal bool SetLocalGroup(string key, int? group)
    {
        if (group is < 0 or > 7) return false;
        GroupOverrides ??= new();
        if (group == null) return GroupOverrides.Remove(key);
        if (LocalGroup(key) == group) return false;
        GroupOverrides[key] = group.Value;
        return true;
    }
}

public sealed class FriendDecoration
{
    public string Note { get; set; } = "";
    // Old saved decorations already used their RGB, so preserve that behavior on upgrade.
    public bool UseCustomColor { get; set; } = true;
    public float R { get; set; } = 1;
    public float G { get; set; } = 1;
    public float B { get; set; } = 1;
}
