using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Config;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace JTweaks.Display;

internal sealed class ZoneQuantityWindow : IDisposable
{
    private const SystemConfigOption Option = SystemConfigOption.DisplayObjectLimitType2;
    private readonly ZoneQuantitySettings settings;
    private readonly IFramework framework;
    private readonly IGameConfig gameConfig;
    private readonly IClientState client;
    private readonly IPlayerState player;
    private readonly ICondition conditions;
    private readonly IDataManager data;
    private readonly IPluginLog log;
    private readonly Func<bool> save;
    private readonly ZoneQuantityPlanner planner = new();
    private bool open, disposed, restoreRequested;
    private uint zone;
    private uint? observed, lastWritten;
    private long readAt;
    private string status = "", search = "";
    private uint pickedZone;
    private int pickedLevel = 5;
    private (uint Id, string Name)[]? zones;

    internal ZoneQuantityWindow(ZoneQuantitySettings settings, IFramework framework, IGameConfig gameConfig,
        IClientState client, IPlayerState player, ICondition conditions, IDataManager data, IPluginLog log, Func<bool> save)
    {
        this.settings = settings; this.framework = framework; this.gameConfig = gameConfig;
        this.client = client; this.player = player; this.conditions = conditions;
        this.data = data; this.log = log; this.save = save;
        settings.Overrides ??= new();
        framework.Update += Update;
    }

    internal void Show() => open = true;
    internal void Toggle() => open = !open;

    internal void SetEnabled(bool enabled)
    {
        if (settings.Enabled == enabled) return;
        settings.Enabled = enabled;
        planner.Reset();
        restoreRequested = !enabled && lastWritten != null;
        if (enabled) status = "";
        save();
    }

    private bool Ready => client.IsLoggedIn && player.IsLoaded && client.TerritoryType != 0 &&
        !conditions[ConditionFlag.BetweenAreas] && !conditions[ConditionFlag.BetweenAreas51] &&
        !conditions[ConditionFlag.LoggingOut] && !conditions[ConditionFlag.WatchingCutscene] &&
        !conditions[ConditionFlag.WatchingCutscene78] && !conditions[ConditionFlag.OccupiedInCutSceneEvent];

    private bool Read(out uint current)
    {
        if (!gameConfig.TryGet(Option, out current) || !ZoneQuantitySettings.Valid(current))
        {
            observed = null;
            status = "Character quantity setting unavailable.";
            return false;
        }
        observed = current;
        return true;
    }

    private bool Apply(uint current, uint target)
    {
        if (current == target) return true;
        // Refuse to write an unexpected config schema or a value outside the native limits.
        if (!ZoneQuantitySettings.Valid(target) || !gameConfig.TryGet(Option, out UIntConfigProperties? bounds) ||
            bounds == null || bounds.Minimum != 0 || bounds.Maximum != 5)
        {
            status = "Display limit setting has changed; no game setting was changed.";
            return false;
        }
        gameConfig.Set(Option, target);
        if (!Read(out uint actual) || actual != target)
        {
            status = "The game did not confirm the requested quantity.";
            return false;
        }
        lastWritten = target;
        return true;
    }

    private void Update(IFramework unused)
    {
        if (disposed || (!settings.Enabled && !open && !restoreRequested)) return;
        try
        {
            if (!client.IsLoggedIn)
            {
                zone = 0; observed = null; planner.Reset(); return;
            }
            bool ready = Ready;
            zone = ready ? client.TerritoryType : 0;
            long now = Environment.TickCount64;
            if (open && ready && now >= readAt) { readAt = now + 1000; Read(out _); }

            if (restoreRequested && !settings.Enabled && ready)
            {
                restoreRequested = false;
                if (Read(out uint current) && current == lastWritten && ZoneQuantitySettings.Valid(settings.Default))
                {
                    if (Apply(current, settings.Default)) status = $"Restored default: {ZoneQuantitySettings.Label(settings.Default)}.";
                }
                lastWritten = null;
            }

            var target = settings.Target(zone);
            if (!settings.Enabled || !planner.Plan(ready, zone, target, now)) return;
            if (Read(out uint existing) && Apply(existing, target!.Value))
                status = $"Applied {ZoneQuantitySettings.Label(target.Value)}.";
        }
        catch (Exception ex)
        {
            planner.Reset();
            settings.Enabled = false; restoreRequested = false;
            status = "Zone quantity stopped after an error. Re-enable to retry.";
            log.Warning(ex, "Zone quantity setting failed.");
            save();
        }
    }

    private string ZoneName(uint id)
    {
        if (id == 0) return "Not in a zone";
        if (data.GetExcelSheet<TerritoryType>().TryGetRow(id, out var row))
        {
            string name = row.PlaceName.ValueNullable?.Name.ExtractText() ?? "";
            if (name.Length != 0) return name;
        }
        return $"Zone {id}";
    }

    private (uint Id, string Name)[] ZoneChoices()
    {
        if (zones != null) return zones;
        zones = data.GetExcelSheet<TerritoryType>()
            .Select(t => (Id: t.RowId, Name: t.PlaceName.ValueNullable?.Name.ExtractText() ?? ""))
            .Where(t => t.Id != 0 && !string.IsNullOrWhiteSpace(t.Name))
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Id).ToArray();
        return zones;
    }

    private static bool LevelCombo(string label, ref int level)
    {
        level = Math.Clamp(level, 0, ZoneQuantitySettings.Labels.Length - 1);
        return ImGui.Combo(label, ref level, string.Join("\0",ZoneQuantitySettings.Labels) + "\0\0");
    }

    private void Changed()
    {
        planner.Reset(); status = ""; save();
    }

    internal void Draw()
    {
        if (!open || disposed) return;
        ImGui.SetNextWindowSize(new Vector2(525, 400), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new Vector2(395, 230), new Vector2(float.MaxValue, float.MaxValue));
        if (ImGui.Begin("Zone Quantity###XIVKitZoneQuantity", ref open))
        {
            bool enabled = settings.Enabled;
            if (ImGui.Checkbox("Enable zone quantity", ref enabled)) SetEnabled(enabled);
            ImGui.SameLine();
            ImGui.TextDisabled(observed is uint v ? $"In game: {ZoneQuantitySettings.Label(v)}" : "In game: unavailable");
            int defaultLevel = (int)settings.Default;
            ImGui.SetNextItemWidth(160);
            if (LevelCombo("Default quantity", ref defaultLevel)) { settings.Default = (uint)defaultLevel; Changed(); }
            ImGui.TextDisabled("Default applies wherever no override exists.");
            ImGui.Separator();
            ImGui.TextUnformatted($"Current zone: {ZoneName(zone)}");
            ImGui.BeginDisabled(zone == 0);
            if (ImGui.Button("Use current zone"))
            { pickedZone = zone; pickedLevel = settings.Overrides.TryGetValue(zone, out uint value) && ZoneQuantitySettings.Valid(value) ? (int)value : 5; }
            ImGui.EndDisabled();
            ImGui.SetNextItemWidth(240);
            if (ImGui.BeginCombo("Zone", pickedZone == 0 ? "Choose a zone" : $"{ZoneName(pickedZone)} ({pickedZone})"))
            {
                ImGui.InputTextWithHint("##zoneSearch", "Search name or ID", ref search, 100);
                if (string.IsNullOrWhiteSpace(search))
                    ImGui.TextDisabled("Type a zone name to search.");
                else
                    foreach (var choice in ZoneChoices().Where(t => t.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || t.Id.ToString() == search).Take(100))
                    {
                        if (ImGui.Selectable($"{choice.Name} ({choice.Id})", pickedZone == choice.Id))
                            pickedZone = choice.Id;
                    }
                ImGui.EndCombo();
            }
            ImGui.SetNextItemWidth(120);
            LevelCombo("Quantity##overrideChoice", ref pickedLevel);
            ImGui.SameLine();
            ImGui.BeginDisabled(pickedZone == 0);
            if (ImGui.Button("Save override") && pickedZone != 0)
            { settings.Overrides[pickedZone] = (uint)pickedLevel; Changed(); }
            ImGui.EndDisabled();
            ImGui.Separator();

            if (settings.Overrides.Count == 0) ImGui.TextDisabled("No zone overrides yet.");
            else if (ImGui.BeginTable("###ZoneOverrides", 3, ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable))
            {
                ImGui.TableSetupColumn("Zone"); ImGui.TableSetupColumn("Quantity", ImGuiTableColumnFlags.WidthFixed, 125);
                ImGui.TableSetupColumn("##Remove", ImGuiTableColumnFlags.WidthFixed, 65); ImGui.TableHeadersRow();
                foreach (var row in settings.Overrides.OrderBy(x => ZoneName(x.Key), StringComparer.OrdinalIgnoreCase).ToArray())
                {
                    ImGui.PushID(row.Key.ToString());
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn(); ImGui.TextUnformatted(ZoneName(row.Key));
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Territory {row.Key}");
                    ImGui.TableNextColumn(); int level = (int)row.Value;
                    ImGui.SetNextItemWidth(-1);
                    if (LevelCombo("##quantity", ref level)) { settings.Overrides[row.Key] = (uint)level; Changed(); }
                    ImGui.TableNextColumn();
                    if (ImGui.SmallButton("Remove")) { settings.Overrides.Remove(row.Key); Changed(); }
                    ImGui.PopID();
                }
                ImGui.EndTable();
            }
            if (enabled && ImGui.Button("Apply now")) planner.Reset();
            if (status.Length > 0) ImGui.TextDisabled(status);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Uses the native game setting; changes are local. Turning the feature off restores your default if XIVKit last changed it.");
        }
        ImGui.End();
    }

    public void Dispose()
    {
        disposed = true;
        framework.Update -= Update;
    }
}
