using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Memory;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace JTweaks.Housing;

// A deliberately bounded, explicitly invoked convenience shortcut. No passive movement or input hooks.
internal sealed unsafe class PrivateRoomShortcut : IDisposable
{
    private enum Phase { Travel, FindDoor, SavedPath, Move, Interact, Choose, Arrive }
    private readonly IDalamudPluginInterface plugin;
    private readonly IFramework framework;
    private readonly IClientState client;
    private readonly IPlayerState player;
    private readonly ICondition conditions;
    private readonly IGameGui gui;
    private readonly IObjectTable objects;
    private readonly ITargetManager targets;
    private readonly ICommandManager commands;
    private readonly IPluginLog log;
    private readonly Func<Property?> currentProperty;
    private readonly Func<bool> enabled;
    private readonly Action<string> say;
    private readonly CancellationTokenSource cancellation = new();
    private Phase? phase;
    private long deadline, next, travelIdleSince;
    private uint hallTerritory;
    private ulong owner;
    private bool ownsTravel, ownsMovement;
    private const float Reach = 3.5f;
    private const string DoorName = "Entrance to Additional Chambers";

    internal PrivateRoomShortcut(IDalamudPluginInterface plugin, IFramework framework, IClientState client,
        IPlayerState player, ICondition conditions, IGameGui gui, IObjectTable objects, ITargetManager targets,
        ICommandManager commands, IPluginLog log, Func<Property?> currentProperty, Func<bool> enabled, Action<string> say)
    {
        this.plugin = plugin; this.framework = framework; this.client = client; this.player = player;
        this.conditions = conditions; this.gui = gui; this.objects = objects; this.targets = targets;
        this.commands = commands; this.log = log; this.currentProperty = currentProperty; this.enabled = enabled; this.say = say;
        framework.Update += Update;
    }

    internal void Queue(RoomCommand command) => _ = framework.RunOnTick(() => Guard(() =>
    {
        if (command == RoomCommand.Stop) { if (phase != null) Finish("Room travel stopped."); return; }
        if (command == RoomCommand.Enter) Begin();
    }), cancellationToken: cancellation.Token);

    private bool Ready => client.IsLoggedIn && player.IsLoaded && objects.LocalPlayer != null &&
        !conditions[ConditionFlag.BetweenAreas] && !conditions[ConditionFlag.BetweenAreas51] && !conditions[ConditionFlag.LoggingOut];
    private bool Forbidden => conditions[ConditionFlag.InCombat] || conditions[ConditionFlag.BoundByDuty] ||
        conditions[ConditionFlag.BoundByDuty56] || conditions[ConditionFlag.BoundByDuty95] ||
        conditions[ConditionFlag.WatchingCutscene] || conditions[ConditionFlag.WatchingCutscene78] || conditions[ConditionFlag.OccupiedInCutSceneEvent];
    private bool Loaded(string name) => plugin.InstalledPlugins.Any(p => p.IsLoaded && p.InternalName == name);
    private bool Busy => plugin.GetIpcSubscriber<bool>("Lifestream.IsBusy").InvokeFunc();
    private bool Visible(string name)
    {
        var addon = gui.GetAddonByName<AtkUnitBase>(name);
        return addon != null && addon->IsVisible;
    }
    private bool HasDialog => Visible("SelectString") || Visible("SelectYesno") || Visible("Talk") || Visible("HousingMenu") || Visible("HousingConfig");

    private void Begin()
    {
        if (phase != null) { say("Room travel is already running. Use /jm room stop to cancel."); return; }
        if (!enabled()) { say("Enable Housing in /xivkit first."); return; }
        if (!Ready || Forbidden || HasDialog || player.ContentId == 0) { say("Close menus and leave combat or duties before using room travel."); return; }
        if (player.CurrentWorld.RowId != player.HomeWorld.RowId) { say("Return to your home world before running /jm room."); return; }
        if (HousingManager.GetOwnedHouseId(EstateType.PersonalChambers).Id == 0) { say("No owned FC private chamber was found."); return; }
        var property = currentProperty();
        if (property == Property.Chamber) { say("You're already in your private chambers."); return; }
        if (Loaded("Lifestream") && Busy) { say("Lifestream is busy; wait for its current route to finish."); return; }
        owner = player.ContentId;
        if (RoomRoute.HallAvailable(property, FindDoor() != null)) { hallTerritory = client.TerritoryType; Advance(Phase.FindDoor, 15000); say("Moving to your private chambers. /jm room stop cancels."); return; }
        if (!Loaded("Lifestream")) { say("Lifestream is required to travel to the FC house."); return; }
        // Lifestream publishes this IPC. Values verified against 2.6.1.10: FC=2, Enter_house=2.
        // We explicitly ask for the hall (not workshop) without changing Lifestream's settings.
        plugin.GetIpcSubscriber<int, int?, object>("Lifestream.EnqueuePropertyShortcut").InvokeAction(2, 2);
        ownsTravel = true;
        travelIdleSince = 0;
        Advance(Phase.Travel, 180000, 1500);
        say("Traveling to your FC house, then your room. /jm room stop cancels.");
    }

    private void Advance(Phase value, int timeout, int delay = 200)
    {
        phase = value;
        var now = Environment.TickCount64;
        deadline = now + timeout;
        next = now + delay;
    }

    private IGameObject? FindDoor() => objects.Where(o => o.IsTargetable && string.Equals(o.Name.TextValue, DoorName, StringComparison.OrdinalIgnoreCase))
        .OrderBy(o => Vector3.Distance(o.Position, objects.LocalPlayer!.Position)).FirstOrDefault();

    private void Update(IFramework _) => Guard(Tick);
    private void Tick()
    {
        if (phase is not { } stage) return;
        var now = Environment.TickCount64;
        if (now >= deadline) { Finish("Room travel timed out. Use the normal entrance if needed."); return; }
        if (!enabled() || !client.IsLoggedIn || conditions[ConditionFlag.LoggingOut] || Forbidden || (player.IsLoaded && player.ContentId != owner))
        { Finish("Room travel cancelled."); return; }
        if (now < next) return;
        next = now + 250;
        if (!Ready)
        {
            if (stage == Phase.Travel) travelIdleSince = 0;
            if (stage is Phase.Move or Phase.SavedPath or Phase.Interact or Phase.FindDoor)
                Finish("Area changed during the approach; room travel stopped.");
            return;
        }
        var property = currentProperty();
        if (stage == Phase.Travel)
        {
            if (Busy) { travelIdleSince = 0; return; }
            ownsTravel = false;
            // Housing identity can be unavailable or mismatched after zoning. The named door
            // is direct evidence of the hall; allow objects time to populate after travel.
            if (!RoomRoute.HallAvailable(property, FindDoor() != null))
            {
                if (travelIdleSince == 0) travelIdleSince = now;
                if (now - travelIdleSince >= 20000) Finish("Couldn't find the additional chambers door after Lifestream travel.");
                return;
            }
            hallTerritory = client.TerritoryType;
            Advance(Phase.FindDoor, 15000);
            return;
        }
        if (stage == Phase.Arrive)
        {
            if (property == Property.Chamber) Finish("Arrived in your private chambers.");
            else if (client.TerritoryType != hallTerritory && property != null) Finish("Unexpected destination; stopped.");
            return;
        }
        if (client.TerritoryType != hallTerritory) { Finish("Left your FC hall; room travel stopped."); return; }
        if (stage == Phase.Choose)
        {
            ChooseRoom();
            return;
        }
        if (HasDialog) { Finish("An unrelated menu opened; room travel stopped."); return; }
        var door = FindDoor();
        if (door == null) return;
        var distance = Vector3.Distance(objects.LocalPlayer!.Position, door.Position);
        if (stage == Phase.SavedPath && Busy) return;
        if (stage == Phase.SavedPath) ownsTravel = false;
        if (distance <= Reach)
        {
            if (ownsMovement) { StopMovement(); Advance(Phase.Interact, 6000, 400); return; }
            targets.Target = door;
            var system = TargetSystem.Instance();
            if (system == null || door.Address == 0) return;
            system->InteractWithObject((NativeObject*)door.Address, false);
            Advance(Phase.Choose, 6000, 250);
            return;
        }
        if (stage == Phase.Move) return;
        if (stage == Phase.Interact) { Finish("Moved out of range of the chamber door."); return; }
        if (stage == Phase.FindDoor && Loaded("Lifestream") && !Busy && plugin.GetIpcSubscriber<bool>("Lifestream.CanMoveToWorkshop").InvokeFunc())
        {
            plugin.GetIpcSubscriber<object>("Lifestream.MoveToWorkshop").InvokeAction();
            ownsTravel = true;
            Advance(Phase.SavedPath, 30000, 700);
            return;
        }
        if (!Loaded("MappingTheRealm")) { Finish("Stand closer to the additional chambers door, or enable MappingTheRealm."); return; }
        targets.Target = door;
        if (!commands.ProcessCommand("/mtr movetarget")) { Finish("MappingTheRealm did not accept the movement command."); return; }
        ownsMovement = true;
        Advance(Phase.Move, 30000);
    }

    private void ChooseRoom()
    {
        if (Visible("SelectYesno") || Visible("Talk")) { Finish("Unexpected dialog; room travel stopped."); return; }
        var addon = gui.GetAddonByName<AddonSelectString>("SelectString");
        if (addon == null || !addon->AtkUnitBase.IsVisible || !addon->AtkUnitBase.IsReady) return;
        var popup = addon->PopupMenu;
        if (popup.EntryNames == null || popup.EntryCount is < 1 or > 32) return;
        var labels = new string[popup.EntryCount];
        for (var i = 0; i < labels.Length; ++i)
        {
            var entry = (nint)popup.EntryNames[i].Value;
            labels[i] = entry == 0 ? "" : MemoryHelper.ReadSeStringNullTerminated(entry).TextValue;
        }
        var index = RoomRoute.FindOwnRoom(labels);
        if (index < 0) { Finish("The own-room option was not recognized; no menu choice was made."); return; }
        var value = default(AtkValue);
        value.SetInt(index);
        if (!addon->AtkUnitBase.FireCallback(1, &value, true)) { Finish("The game did not accept the room selection."); return; }
        Advance(Phase.Arrive, 30000, 400);
    }

    private void StopMovement()
    {
        if (!ownsMovement) return;
        ownsMovement = false;
        if (Loaded("MappingTheRealm")) commands.ProcessCommand("/mtr stop");
    }
    private void Finish(string message)
    {
        phase = null;
        try { StopMovement(); }
        catch (Exception ex) { log.Warning("Room travel movement stop failed ({Type}).", ex.GetType().Name); }
        if (ownsTravel)
        {
            ownsTravel = false;
            try { if (Loaded("Lifestream")) plugin.GetIpcSubscriber<object>("Lifestream.Abort").InvokeAction(); }
            catch (Exception ex) { log.Warning("Room travel cancellation failed ({Type}).", ex.GetType().Name); }
        }
        say(message);
    }
    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception ex) { log.Warning("Private-room shortcut stopped ({Type}).", ex.GetType().Name); Finish("Room travel stopped after a plugin error."); }
    }
    public void Dispose()
    {
        cancellation.Cancel();
        framework.Update -= Update;
        if (phase != null) Finish("Room travel cancelled.");
        cancellation.Dispose();
    }
}
