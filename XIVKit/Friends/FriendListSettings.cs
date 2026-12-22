namespace JTweaks.Friends;

public sealed class FriendListSettings
{
    public bool Enabled { get; set; }
    public bool BackgroundRefresh { get; set; } = true;
    public int IntervalMinutes { get; set; } = 10;
    public bool RefreshOnOpen { get; set; }
    public bool OnlineFirst { get; set; } = true;
    public int Sort { get; set; }
    public Dictionary<string, FriendDecoration> Decorations { get; set; } = new();
}

public sealed class FriendDecoration
{
    public string Note { get; set; } = "";
    public float R { get; set; } = 1;
    public float G { get; set; } = 1;
    public float B { get; set; } = 1;
}
