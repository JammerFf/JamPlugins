using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using Lumina.Excel.Sheets;
using Status = FFXIVClientStructs.FFXIV.Client.UI.Info.InfoProxyCommonList.CharacterData.OnlineStatus;

namespace JTweaks.Friends;

internal sealed unsafe class FriendListWindow : IDisposable
{
    private readonly FriendListSettings settings;
    private readonly IDalamudPluginInterface plugin;
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly IPlayerState player;
    private readonly IObjectTable objects;
    private readonly ICondition conditions;
    private readonly IDataManager data;
    private readonly IPluginLog log;
    private readonly Func<bool> save;
    private readonly Action<string> say;
    private readonly FriendRefreshClock clock = new();
    private readonly CrossWorldRefreshQueue crossWorld = new();
    private readonly CancellationTokenSource stop = new();
    private readonly Dictionary<ushort, string> worlds = new();
    private readonly Dictionary<ushort, string> places = new();
    private readonly Dictionary<byte,string> jobs = new();
    private Row[] rows = [];
    private ulong owner;
    private ushort currentWorld;
    private long nextRead;
    private bool open, showSettings, disposed, pendingRefresh, pendingCrossWorld, onlineOnly;
    private string search = "";
    private readonly FriendNotice notice = new();
    private int groupFilter;
    private string[] groupNames = ["All", "None", "Star", "Circle", "Triangle", "Diamond", "Heart", "Spade", "Club"];
    private sealed record Row(ulong Id, string Name, ushort Home, ushort Current, string HomeName, string Location, string Job,
        string Fc, string Lang, string Group, int GroupId, Status State, bool Online, bool Pending);
    private enum ActionKind { Tell, Invite, Estate, Plate, Info, Check }

    internal FriendListWindow(FriendListSettings settings, IDalamudPluginInterface plugin, IFramework framework,
        IClientState client, IPlayerState player, IObjectTable objects, ICondition conditions, IDataManager data, IPluginLog log,
        Func<bool> save, Action<string> say)
    {
        this.settings = settings; this.plugin = plugin; this.framework = framework; this.client = client;
        this.player = player; this.objects = objects; this.conditions = conditions; this.data = data; this.log = log; this.save = save; this.say = say;
        framework.Update += Update;
    }
    private bool Ready => client.IsLoggedIn && player.IsLoaded && objects.LocalPlayer != null && player.ContentId != 0 &&
        !conditions[ConditionFlag.BetweenAreas] && !conditions[ConditionFlag.BetweenAreas51] &&
        !conditions[ConditionFlag.LoggingOut];
    private bool Conflict => plugin.InstalledPlugins.Any(p => p.IsLoaded &&
        (p.InternalName == "BetterFriendList" || p.InternalName == "JamsFriendList" || p.InternalName == "FriendLoginNotifier"));
    private bool SafeRequest()
    {
        if (!Ready || conditions[ConditionFlag.BoundByDuty] ||
            conditions[ConditionFlag.BoundByDuty56] || conditions[ConditionFlag.BoundByDuty95] ||
            conditions[ConditionFlag.WatchingCutscene] || conditions[ConditionFlag.WatchingCutscene78] ||
            conditions[ConditionFlag.OccupiedInCutSceneEvent]) return false;
        var main = GameMain.Instance();
        if (main == null || main->CurrentContentFinderConditionId != 0) return false;
        var party = InfoProxyPartyMember.Instance();
        if (party != null && party->EntryCount != 0)
        {
            var self = party->GetEntryByContentId(player.ContentId);
            if (self != null)
            {
                var flags = self->State;
                return flags != Status.Offline && (flags & (Status.Disconnected | Status.NotFound | Status.OfflineExd |
                    Status.ViewingCutscene | Status.InDuty)) == 0;
            }
        }
        // Solo and initial-login clients can temporarily lack a party proxy entry.
        var local = objects.LocalPlayer;
        if (local == null || !data.GetExcelSheet<OnlineStatus>(Dalamud.Game.ClientLanguage.English)
            .TryGetRow(local.OnlineStatus.RowId, out var state)) return false;
        string name = state.Name.ExtractText();
        return FriendRefreshClock.AllowsStatusName(name);
    }
    internal void Toggle()
    {
        if (!settings.Enabled) { say("Friend List is off. Enable it in /xivkit."); return; }
        open = !open;
        if (open)
        {
            nextRead = 0;
            if (settings.RefreshOnOpen && !crossWorld.Active && !pendingCrossWorld) pendingRefresh = true;
        }
    }
    internal void Hide()
    {
        open = showSettings = pendingRefresh = pendingCrossWorld = false;
        crossWorld.Cancel();
        rows = []; owner = 0; currentWorld = 0; nextRead = 0; clock.Reset(); notice.Clear();
    }
    private string WorldName(ushort id) => id == 0 ? "" : worlds.TryGetValue(id, out var value) ? value :
        worlds[id] = data.GetExcelSheet<World>().TryGetRow(id, out var world) ? world.Name.ExtractText() : "?";
    private string Place(ushort id) => id == 0 ? "" : places.TryGetValue(id, out var value) ? value :
        places[id] = data.GetExcelSheet<TerritoryType>().TryGetRow(id, out var territory) ? territory.PlaceName.ValueNullable?.Name.ExtractText() ?? "" : "";
    private string JobName(byte id) => id == 0 ? "" : jobs.TryGetValue(id, out var value) ? value :
        jobs[id] = data.GetExcelSheet<ClassJob>().TryGetRow(id, out var job) ? job.Abbreviation.ExtractText() : "";
    private static string Languages(byte mask)
    {
        string lang = "";
        for (int i = 0; i < 4; i++) lang += (mask & (1 << i)) != 0 ? "JEDF"[i] : '-';
        return lang;
    }
    private static string Symbol(int group) => group switch { 1 => "★", 2 => "●", 3 => "▲", 4 => "◆", 5 => "♥", 6 => "♠", 7 => "♣", _ => "" };
    private static bool IsOnline(Status state) => (state & Status.Online) != 0 &&
        (state & (Status.Disconnected | Status.NotFound | Status.OfflineExd)) == 0;
    private void ReadCache(long now)
    {
        var proxy = InfoProxyFriendList.Instance();
        if (proxy == null || proxy->EntryCount > 200) return;
        var result = new List<Row>((int)proxy->EntryCount);
        var ids = new HashSet<ulong>();
        for (uint i = 0; i < proxy->EntryCount; i++)
        {
            var f = proxy->GetEntry(i);
            if (f == null || f->ContentId == 0 || !ids.Add(f->ContentId)) continue;
            var name = f->NameString;
            if (string.IsNullOrWhiteSpace(name)) continue;
            bool online = IsOnline(f->State);
            var home = WorldName(f->HomeWorld);
            var area = online && f->CurrentWorld == currentWorld ? Place(f->Location) : WorldName(f->CurrentWorld);
            if (string.IsNullOrEmpty(area)) area = home;
            if (!online) area = home;
            var group = (int)f->Group;
            result.Add(new(f->ContentId, name, f->HomeWorld, f->CurrentWorld, home, area,
                online ? JobName(f->Job) : "", f->FCTagString, Languages((byte)f->Languages),
                Symbol(group), group, f->State, online, f->WaitingForFriendListApproval));
        }
        // Keep the last complete snapshot visible during an ordinary request's partial response.
        if (result.Count < rows.Length && clock.Accepted is long accepted && now - accepted < 20_000) return;
        rows = result.ToArray();
    }
    private bool TryRefresh(long now, bool automatic)
    {
        if (!settings.Enabled || !clock.CanRequest(now, automatic) || Conflict || !SafeRequest())
        {
            if (automatic) clock.Defer(now);
            else notice.Show(now, Conflict ? "Disable the other friend list plugin first." : "Refresh isn't available right now (loading, duty or cutscene).");
            return false;
        }
        var proxy = InfoProxyFriendList.Instance();
        if (proxy == null)
        {
            if (automatic) clock.Defer(now);
            else notice.Show(now, "Friend data not ready.");
            return false;
        }
        // The game's documented general friend-list request, not crafted packets or per-friend polling.
        clock.Attempt(now, settings.IntervalMinutes, false);
        bool success = proxy->RequestData();
        clock.Attempt(now, settings.IntervalMinutes, success);
        if (!automatic) notice.Show(now, success ? "Friend list requested. The game may take a moment to respond." : "The game did not accept the request.");
        return success;
    }
    private void Update(IFramework _)
    {
        if (disposed || !settings.Enabled) return;
        try
        {
            if (!client.IsLoggedIn || !player.IsLoaded)
            {
                if (!client.IsLoggedIn) { rows = []; owner = 0; currentWorld = 0; clock.Reset(); pendingRefresh = false; }
                crossWorld.Cancel(); pendingCrossWorld = false;
                return;
            }
            if (owner != player.ContentId || currentWorld != player.CurrentWorld.RowId)
            {
                // Character/world separation: never show the previous character's cache.
                if (owner != player.ContentId) clock.Reset();
                crossWorld.Cancel(); pendingCrossWorld = false;
                owner = player.ContentId;
                currentWorld = (ushort)player.CurrentWorld.RowId;
                rows = []; nextRead = 0;
            }
            long now = Environment.TickCount64;
            if (Ready && now >= nextRead)
            {
                nextRead = now + (open || crossWorld.Active ? 1000 : 5000);
                ReadCache(now);
            }
            // A user-started cross-world queue continues when the window is hidden.
            if (pendingRefresh)
            {
                pendingRefresh = false;
                crossWorld.Cancel(); pendingCrossWorld = false;
                TryRefresh(now, false);
            }
            if (pendingCrossWorld)
            {
                pendingCrossWorld = false;
                StartCrossWorld(now);
            }
            if (crossWorld.Active) UpdateCrossWorld(now);
            else if (crossWorld.CanSend(now) && clock.Poll(now, settings.BackgroundRefresh, settings.IntervalMinutes))
                TryRefresh(now, true);
        }
        catch (Exception ex)
        {
            settings.BackgroundRefresh = false;
            crossWorld.Cancel(); pendingCrossWorld = false;
            notice.Show(Environment.TickCount64, "Friend refresh stopped after an error. Re-enable in Settings after checking /xllog.");
            nextRead = Environment.TickCount64 + 5000;
            log.Warning(ex, "Friend list update failed.");
        }
    }
    private bool CrossWorldRow(Row row) => CrossWorldRefreshQueue.Eligible(row.Home, row.Current, currentWorld, row.Online, row.Pending);
    private void StartCrossWorld(long now)
    {
        if (!SafeRequest() || Conflict)
        {
            notice.Show(now, "Cross-world refresh isn't available right now.");
            return;
        }
        if (!crossWorld.Start(rows.Where(CrossWorldRow).Select(row => row.Id)))
            notice.Show(now, "No cross-world friends to check.");
    }
    private void UpdateCrossWorld(long now)
    {
        if (!SafeRequest() || Conflict)
        {
            crossWorld.Cancel();
            notice.Show(now, "Cross-world refresh stopped.");
            return;
        }
        if (!crossWorld.CanSend(now) || (clock.Accepted is long last && now - last < CrossWorldRefreshQueue.MaxSpacing)) return;
        var proxy = InfoProxyFriendList.Instance();
        var agent = AgentFriendlist.Instance();
        if (proxy == null || agent == null || proxy->EntryCount > 200)
        {
            crossWorld.Cancel();
            notice.Show(now, "Friend data not ready; cross-world refresh stopped.");
            return;
        }
        if (!crossWorld.TryTake(now, out var id)) return;
        var snapshot = rows.FirstOrDefault(row => row.Id == id);
        var friend = proxy->GetEntryByContentId(id);
        if (snapshot != null && friend != null && friend->NameString == snapshot.Name && friend->HomeWorld == snapshot.Home &&
            CrossWorldRefreshQueue.Eligible(friend->HomeWorld, friend->CurrentWorld, currentWorld, IsOnline(friend->State), friend->WaitingForFriendListApproval))
        {
            agent->RequestFriendInfo(id);
            crossWorld.MarkRequested();
        }
        if (!crossWorld.Active)
            notice.Show(now, $"Cross-world refresh: {crossWorld.Requested} requests sent. The game may still be responding.");
    }
    private string Key(Row row) => $"{owner}:{row.Id}";
    private void QueueAction(Row row, ActionKind kind)
    {
        ulong caller = owner;
        _ = framework.RunOnTick(() =>
        {
            if (disposed || !settings.Enabled || !Ready || caller != player.ContentId || caller != owner) return;
            var proxy = InfoProxyFriendList.Instance();
            if (proxy == null) return;
            var f = proxy->GetEntryByContentId(row.Id);
            if (f == null || f->NameString != row.Name || f->HomeWorld != row.Home || f->WaitingForFriendListApproval)
            { notice.Show(Environment.TickCount64, "Friend entry changed. Refresh the list and try again."); return; }
            try
            {
                switch (kind)
                {
                    case ActionKind.Tell:
                        if (row.HomeName == "?" || row.HomeName.Length == 0 || row.Name.Any(char.IsControl)) return;
                        var ui = UIModule.Instance();
                        if (ui == null) return;
                        using (var input = new Utf8String($"/tell {row.Name}@{row.HomeName}"))
                            ui->ProcessChatBoxEntry(&input);
                        break;
                    case ActionKind.Invite:
                        if (!IsOnline(f->State) || !SafeRequest()) return;
                        var invite = InfoProxyPartyInvite.Instance();
                        if (invite == null) return;
                        if (f->CurrentWorld == currentWorld)
                            invite->InviteToParty(row.Id, row.Name, f->HomeWorld);
                        else invite->InviteToPartyContentId(row.Id, f->CurrentWorld);
                        break;
                    case ActionKind.Estate:
                        if (!SafeRequest()) return;
                        var agent = AgentFriendlist.Instance();
                        if (agent != null) agent->OpenFriendEstateTeleportation(row.Id);
                        break;
                    case ActionKind.Plate:
                        var card = AgentCharaCard.Instance();
                        if (SafeRequest() && card != null) card->OpenCharaCard(row.Id);
                        break;
                    case ActionKind.Info:
                        var detail = AgentDetail.Instance();
                        if (SafeRequest() && detail != null) detail->OpenForCharacterData(f, null, 0);
                        break;
                    case ActionKind.Check:
                        if (!SafeRequest() || Conflict) return;
                        var friendAgent = AgentFriendlist.Instance();
                        if (friendAgent == null) return;
                        crossWorld.Cancel(); pendingCrossWorld = false;
                        crossWorld.NoteManualRequest(Environment.TickCount64);
                        friendAgent->RequestFriendInfo(row.Id); // Manual click.
                        break;
                }
            }
            catch (Exception ex) { log.Warning(ex, "Friend list action failed."); notice.Show(Environment.TickCount64, "Friend action unavailable."); }
        }, cancellationToken: stop.Token);
    }
    private static bool Icon(string id, FontAwesomeIcon icon, string hint, bool enabled = true)
    {
        ImGui.BeginDisabled(!enabled);
        bool clicked = ImGuiComponents.IconButton(id, icon);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(hint);
        ImGui.EndDisabled();
        return clicked && enabled;
    }
    private IEnumerable<Row> Visible()
    {
        var list = rows.Where(r => (!onlineOnly || r.Online) && (groupFilter == 0 || EffectiveGroup(r) == groupFilter - 1) &&
            (search.Length == 0 || r.Name.Contains(search, StringComparison.OrdinalIgnoreCase) || r.HomeName.Contains(search, StringComparison.OrdinalIgnoreCase)));
        IOrderedEnumerable<Row> ordered = list.OrderBy(r => settings.OnlineFirst && !r.Online);
        return settings.Sort switch
        {
            1 => ordered.ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase),
            2 => ordered.ThenBy(r => r.HomeName, StringComparer.OrdinalIgnoreCase),
            3 => ordered.ThenBy(r => FriendListSettings.GroupSortKey(EffectiveGroup(r))),
            4 => ordered.ThenBy(r => r.Location, StringComparer.OrdinalIgnoreCase),
            5 => ordered.ThenBy(r => r.Fc, StringComparer.OrdinalIgnoreCase),
            6 => ordered.ThenBy(r => r.Job, StringComparer.OrdinalIgnoreCase),
            _ => ordered
        };
    }
    internal void Draw()
    {
        if (!settings.Enabled || !open || disposed) return;
        ImGui.SetNextWindowSize(new Vector2(850, 575), ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new Vector2(540, 300), new Vector2(float.MaxValue, float.MaxValue));
        if (ImGui.Begin("Friend list###XIVKitFriends", ref open))
        {
            if (Icon("refresh", FontAwesomeIcon.Sync, "Refresh list now")) pendingRefresh = true;
            ImGui.SameLine();
            if (Icon("crossWorldRefresh", crossWorld.Active ? FontAwesomeIcon.Stop : FontAwesomeIcon.Globe,
                crossWorld.Active ? "Stop cross-world refresh" : "Refresh cross-world friends (continues when closed; click again to stop)", crossWorld.Active || (Ready && rows.Any(CrossWorldRow) && !Conflict)))
            {
                if (crossWorld.Active) { crossWorld.Cancel(); pendingCrossWorld = false; notice.Show(Environment.TickCount64, "Cross-world refresh stopped."); }
                else pendingCrossWorld = true;
            }
            ImGui.SameLine();
            if (Icon("settings", FontAwesomeIcon.Cog, "Friend List settings")) showSettings = !showSettings;
            ImGui.SameLine();
            ImGui.TextUnformatted($"{rows.Count(r => r.Online)} online / {rows.Length} friends");
            if (Conflict) ImGui.TextWrapped("Disable BetterFriendList or another active friend-list polling plugin before refreshing.");
            if (!Ready) ImGui.TextDisabled("Waiting for your character to load.");
            else if (rows.Length == 0) ImGui.TextDisabled("No friends in the game cache yet. Use Refresh or wait for the background request.");
            if (notice.TextAt(Environment.TickCount64) is { } message) ImGui.TextWrapped(message);
            if (crossWorld.Active) ImGui.TextDisabled($"Cross-world: {crossWorld.Requested} requested, {crossWorld.Remaining} remaining.");
            if (showSettings) DrawSettings();
            ImGui.SetNextItemWidth(160);
            ImGui.InputTextWithHint("##friendSearch", "Search name or world", ref search, 100);
            ImGui.SameLine();
            ImGui.Checkbox("Online only", ref onlineOnly);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(100);
            ImGui.Combo("##friendgroup", ref groupFilter, string.Join("\0", groupNames) + "\0\0");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(110);
            int sort = Math.Clamp(settings.Sort, 0, 6);
            if (ImGui.Combo("Sort", ref sort, "Game order\0Name\0Home world\0Group\0Location\0Company\0Job\0"))
            { settings.Sort = sort; save(); }
            if (ImGui.BeginTable("###FriendRows", 7, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.Resizable | ImGuiTableFlags.ScrollY | ImGuiTableFlags.ScrollX))
            {
                ImGui.TableSetupColumn("Grp", ImGuiTableColumnFlags.WidthFixed, 32);
                ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthFixed, 156);
                ImGui.TableSetupColumn("Action", ImGuiTableColumnFlags.WidthFixed, 158);
                ImGui.TableSetupColumn("Job", ImGuiTableColumnFlags.WidthFixed, 38);
                ImGui.TableSetupColumn("Location", ImGuiTableColumnFlags.WidthFixed, 190);
                ImGui.TableSetupColumn("Company", ImGuiTableColumnFlags.WidthFixed, 70);
                ImGui.TableSetupColumn("Lang", ImGuiTableColumnFlags.WidthFixed, 45);
                ImGui.TableSetupScrollFreeze(0, 1);
                ImGui.TableHeadersRow();
                foreach (var row in Visible()) DrawRow(row);
                ImGui.EndTable();
            }
        }
        ImGui.End();
    }
    private void DrawSettings()
    {
        bool bg = settings.BackgroundRefresh;
        if (ImGui.Checkbox("Refresh in background", ref bg)) { settings.BackgroundRefresh = bg; save(); }
        ImGui.SameLine();
        if (ImGui.RadioButton("5 min", FriendRefreshClock.Minutes(settings.IntervalMinutes) == 5)) { settings.IntervalMinutes = 5; save(); }
        ImGui.SameLine();
        if (ImGui.RadioButton("10 min", FriendRefreshClock.Minutes(settings.IntervalMinutes) == 10)) { settings.IntervalMinutes = 10; save(); }
        bool refresh = settings.RefreshOnOpen;
        if (ImGui.Checkbox("Refresh when opening", ref refresh)) { settings.RefreshOnOpen = refresh; save(); }
        ImGui.SameLine();
        bool first = settings.OnlineFirst;
        if (ImGui.Checkbox("Online first", ref first)) { settings.OnlineFirst = first; save(); }
        Vector3 onlineColor = settings.DefaultColor(true), offlineColor = settings.DefaultColor(false);
        if (ImGui.ColorEdit3("Online color", ref onlineColor, ImGuiColorEditFlags.NoInputs))
        { settings.SetDefaultColor(true, onlineColor); save(); }
        ImGui.SameLine();
        if (ImGui.ColorEdit3("Offline color", ref offlineColor, ImGuiColorEditFlags.NoInputs))
        { settings.SetDefaultColor(false, offlineColor); save(); }
        ImGui.SameLine();
        if (ImGui.SmallButton("Reset colors")) { settings.ResetColors(); save(); }
        if (settings.BackgroundRefresh)
        {
            long now = Environment.TickCount64, seconds = clock.Seconds(now);
            ImGui.TextDisabled(clock.Waiting ? "Waiting for a safe time." : $"Next refresh: {seconds / 60}:{seconds % 60:00}");
            if (clock.Accepted is long last) ImGui.TextDisabled($"Last list request: {(now-last)/1000}s ago.");
        }
        ImGui.Separator();
    }
    private int EffectiveGroup(Row row) => settings.EffectiveGroup(Key(row), row.GroupId);

    private void DrawGroupChoices(Row row)
    {
        var key = Key(row);
        int? local = settings.LocalGroup(key);
        if (ImGui.MenuItem("Use game group", "", local == null) && settings.SetLocalGroup(key, null)) save();
        ImGui.Separator();
        for (int group = 0; group <= 7; group++)
        {
            string label = group == 0 ? "None" : $"{Symbol(group)} {groupNames[group + 1]}";
            if (ImGui.MenuItem(label, "", local == group) && settings.SetLocalGroup(key, group)) save();
        }
    }

    private void DrawRow(Row row)
    {
        ImGui.PushID(row.Id.ToString());
        ImGui.TableNextRow();
        ImGui.TableSetColumnIndex(0);
        int effectiveGroup = EffectiveGroup(row);
        if (ImGui.Selectable(effectiveGroup == 0 ? "–##group" : $"{Symbol(effectiveGroup)}##group"))
            ImGui.OpenPopup("groupPicker");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"Group: {groupNames[effectiveGroup + 1]}\nClick to edit locally in XIVKit.\nGame group: {groupNames[Math.Clamp(row.GroupId, 0, 7) + 1]}");
        if (ImGui.BeginPopup("groupPicker"))
        {
            ImGui.TextDisabled("XIVKit group (local)");
            DrawGroupChoices(row);
            ImGui.EndPopup();
        }
        ImGui.TableSetColumnIndex(1);
        settings.Decorations ??= new();
        settings.Decorations.TryGetValue(Key(row), out var decor);
        var color = settings.NameColor(row.Online, decor);
        ImGui.TextColored(color, (row.Pending ? "? " : row.Online ? "● " : "○ ") + row.Name);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"{row.Name}@{row.HomeName}\n{row.State}" + (string.IsNullOrEmpty(decor?.Note) ? "" : "\n" + decor.Note));
        if (ImGui.BeginPopupContextItem("friendedit"))
        {
            decor ??= new FriendDecoration { UseCustomColor = false };
            string note = decor.Note ?? "";
            bool custom = decor.UseCustomColor;
            Vector3 rgb = custom ? new(decor.R, decor.G, decor.B) : settings.DefaultColor(row.Online);
            bool changed = ImGui.InputText("Note", ref note, 256);
            changed |= ImGui.Checkbox("Custom name color", ref custom);
            if (custom) changed |= ImGui.ColorEdit3("Name color", ref rgb, ImGuiColorEditFlags.NoInputs);
            if (changed) { decor.Note = note; decor.UseCustomColor = custom; decor.R=rgb.X; decor.G=rgb.Y; decor.B=rgb.Z; settings.Decorations[Key(row)] = decor; save(); }
            if (ImGui.Button("Clear note/color")) { settings.Decorations.Remove(Key(row)); save(); }
            if (ImGui.BeginMenu("Group (local)")) { DrawGroupChoices(row); ImGui.EndMenu(); }
            ImGui.EndPopup();
        }
        ImGui.TableSetColumnIndex(2);
        bool ready = Ready && !row.Pending;
        if (Icon("estate", FontAwesomeIcon.Home, "Open estate teleport menu", ready)) QueueAction(row, ActionKind.Estate);
        ImGui.SameLine();
        if (Icon("invite", FontAwesomeIcon.Users, "Invite to party", ready && row.Online)) QueueAction(row, ActionKind.Invite);
        ImGui.SameLine();
        if (Icon("tell", FontAwesomeIcon.Comment, "Open tell", ready)) QueueAction(row, ActionKind.Tell);
        ImGui.SameLine();
        if (Icon("plate", FontAwesomeIcon.AddressCard, "Open adventurer plate", ready)) QueueAction(row, ActionKind.Plate);
        ImGui.SameLine();
        if (Icon("info", FontAwesomeIcon.InfoCircle, "Show social details", ready)) QueueAction(row, ActionKind.Info);
        ImGui.TableSetColumnIndex(3); ImGui.TextUnformatted(row.Job);
        ImGui.TableSetColumnIndex(4); ImGui.TextUnformatted(row.Location);
        if (CrossWorldRow(row))
        {
            ImGui.SameLine();
            if (Icon("check", FontAwesomeIcon.Sync, "Check this friend's status (manual)", ready)) QueueAction(row, ActionKind.Check);
        }
        ImGui.TableSetColumnIndex(5); ImGui.TextUnformatted(row.Fc);
        ImGui.TableSetColumnIndex(6); ImGui.TextUnformatted(row.Lang);
        ImGui.PopID();
    }
    public void Dispose()
    {
        disposed = true; framework.Update -= Update; stop.Cancel(); stop.Dispose(); Hide();
    }
}
