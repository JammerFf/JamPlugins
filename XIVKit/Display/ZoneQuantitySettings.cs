namespace JTweaks.Display;

public sealed class ZoneQuantitySettings
{
    // Native SystemConfigOption.DisplayObjectLimitType2 (Patch 7.3+).
    public bool Enabled { get; set; }
    public uint Default { get; set; } = 0;
    public Dictionary<uint, uint> Overrides { get; set; } = new();

    internal static readonly string[] Labels = ["Automatic", "Maximum", "High", "Normal", "Low", "Minimum"];
    internal static bool Valid(uint value) => value < Labels.Length;
    internal static string Label(uint value) => Valid(value) ? Labels[value] : "Unknown";

    internal uint? Target(uint territory)
    {
        if (territory == 0) return null;
        if (Overrides != null && Overrides.TryGetValue(territory, out var value)) return Valid(value) ? value : null;
        return Valid(Default) ? Default : null;
    }
}

// One application per stable combination of territory and target, never a per-frame setter.
// Failed requests are not retried until the zone/target changes or the user explicitly retries.
internal sealed class ZoneQuantityPlanner
{
    private (uint Zone, uint Target)? pending, attempted;
    private long since;

    internal bool Plan(bool ready, uint zone, uint? target, long now)
    {
        if (!ready || zone == 0 || target == null || !ZoneQuantitySettings.Valid(target.Value))
        {
            pending = null;
            return false;
        }
        var key = (zone, target.Value);
        if (pending != key)
        {
            pending = key;
            since = now;
            // A genuine change of territory or target allows a fresh application next time.
            if (attempted != key) attempted = null;
        }
        if (attempted == key || now - since < 500) return false;
        attempted = key;
        return true;
    }

    internal void Reset() { pending = attempted = null; since = 0; }
}
