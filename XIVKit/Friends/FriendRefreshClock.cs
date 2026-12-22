namespace JTweaks.Friends;

// Monotonic, single-request schedule, shared by manual and automatic refresh.
internal sealed class FriendRefreshClock
{
    internal const long Cooldown = 30_000;
    private long? due;
    private long? attempted;
    private int interval;
    internal bool Waiting { get; private set; }
    internal long? Accepted { get; private set; }
    internal static int Minutes(int value) => value == 5 ? 5 : 10;
    internal static bool AllowsStatusName(string name) =>
        !string.IsNullOrWhiteSpace(name) &&
        !name.Contains("cutscene", StringComparison.OrdinalIgnoreCase) &&
        !name.Contains("in duty", StringComparison.OrdinalIgnoreCase) &&
        !name.Contains("offline", StringComparison.OrdinalIgnoreCase) &&
        !name.Contains("disconnected", StringComparison.OrdinalIgnoreCase);
    internal bool Poll(long now, bool enabled, int minutes)
    {
        if (!enabled) { due = null; Waiting = false; return false; }
        int chosen = Minutes(minutes);
        if (due is null)
        {
            interval = chosen;
            due = attempted is long last ? Math.Max(now, last + chosen * 60_000L) : now;
        }
        else if (chosen != interval)
        {
            interval = chosen;
            due = now + chosen * 60_000L;
            Waiting = false;
        }
        return now >= due;
    }
    internal bool CanRequest(long now, bool automatic = true) => !automatic || attempted is null || now - attempted.Value >= Cooldown;
    internal void Attempt(long now, int minutes, bool accepted)
    {
        attempted = now;
        if (accepted) Accepted = now;
        interval = Minutes(minutes);
        due = now + interval * 60_000L;
        Waiting = false;
    }
    internal void Defer(long now) { due = now + 15_000; Waiting = true; }
    internal long Seconds(long now) => due is long t ? Math.Max(0, (t - now + 999) / 1000) : 0;
    internal void Reset() { due = null; attempted = null; Accepted = null; Waiting = false; interval = 0; }
}

// Simple transient UI notification. Monotonic time makes display independent of wall-clock changes.
internal sealed class FriendNotice
{
    private string? text;
    private long expires;
    internal void Show(long now, string value) { text = value; expires = now + 5_000; }
    internal string? TextAt(long now) => now < expires ? text : null;
    internal void Clear() { text = null; expires = 0; }
}
