using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Memory;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using MainCommand = Lumina.Excel.Sheets.MainCommand;

namespace JTweaks.Housing;

internal sealed unsafe class HousingShortcut : IDisposable
{
    private readonly IFramework framework;
    private readonly IGameGui gui;
    private readonly IClientState client;
    private readonly IDataManager data;
    private readonly IPluginLog log;
    private readonly IAddonLifecycle lifecycle;
    private readonly IPlayerState player;
    private readonly ICondition conditions;
    private readonly Action<string> say;
    private readonly Func<Request, bool> enabled;
    private readonly CancellationTokenSource stop = new();
    private Navigation? pending;
    private uint? housingCommand;
    private const string BrightnessWindow = "HousingDimmingMenu";

    private sealed record Navigation(Request Request, uint Territory, long Deadline, Step Step,
        string[]? Previous = null, nint ConfigAddress = 0, uint ConfigMask = 0, ulong IndoorHouse = 0,
        nint DimmingAddress = 0, int? SliderTarget = null, bool ApplySent = false);

    internal HousingShortcut(IFramework framework, IGameGui gui, IClientState client, IDataManager data,
        IPluginLog log, IAddonLifecycle lifecycle, IPlayerState player, ICondition conditions, Func<Request, bool> enabled, Action<string> say)
    {
        this.framework = framework;
        this.gui = gui;
        this.client = client;
        this.data = data;
        this.log = log;
        this.lifecycle = lifecycle;
        this.player = player;
        this.conditions = conditions;
        this.say = say;
        this.enabled = enabled;
        framework.Update += OnUpdate;
        lifecycle.RegisterListener(AddonEvent.PostSetup, "HousingConfig", ConfigOpened);
    }

    internal void Queue(Request request)
    {
        _ = framework.RunOnTick(() => Guard(() => Begin(request)), cancellationToken: stop.Token);
    }

    private bool CanControl(Property property)
    {
        if (!player.IsLoaded || player.CurrentWorld.RowId == 0 || player.CurrentWorld.RowId != player.HomeWorld.RowId
            || conditions[ConditionFlag.BoundByDuty] || conditions[ConditionFlag.BoundByDuty56]
            || conditions[ConditionFlag.BoundByDuty95]) return false;
        return HousingManager.GetOwnedHouseId(EstateFor(property)).Id != 0;
    }

    private static EstateType EstateFor(Property property) => property switch
    {
        Property.Chamber => EstateType.PersonalChambers,
        Property.Fc => EstateType.FreeCompanyEstate,
        Property.Private => EstateType.PersonalEstate,
        Property.Apartment => EstateType.ApartmentRoom,
        _ => throw new ArgumentOutOfRangeException(nameof(property))
    };

    internal Property? CurrentProperty()
    {
        if (!client.IsLoggedIn || !player.IsLoaded || player.CurrentWorld.RowId == 0
            || player.CurrentWorld.RowId != player.HomeWorld.RowId) return null;

        var housing = HousingManager.Instance();
        if (housing == null || !housing->IsInside() || housing->IsInWorkshop()) return null;

        var current = housing->GetCurrentIndoorHouseId();
        if (current.Id == 0) return null;

        // Only preselect an exact owned location. An FC chamber and hall can share a plot.
        var owned = Enum.GetValues<Property>().Select(property =>
            (property, Location(HousingManager.GetOwnedHouseId(EstateFor(property))))).ToArray();
        var originalDistrict = HousingManager.GetOriginalHouseTerritoryTypeId();
        return Routes.MatchCurrentProperty(Location(current),
            originalDistrict <= ushort.MaxValue ? (ushort)originalDistrict : (ushort)0, owned);
    }

    private static PropertyLocation Location(HouseId house) =>
        new(house.WorldId, house.TerritoryTypeId, house.Unit.Value, house.WardIndex, house.RoomNumber);

    private void Begin(Request request)
    {
        if (!enabled(request)) return;
        if (!client.IsLoggedIn) { say("Log in first."); return; }

        ulong indoorHouse = 0;
        if (request.Route == Route.Brightness)
        {
            var housing = HousingManager.Instance();
            if (housing == null || !housing->IsInside())
            {
                say("Try this from inside a house or private room.");
                return;
            }
            if (request.BrightnessLevel is { } level)
            {
                if (!Routes.IsBrightnessLevel(level) || !housing->HasHousePermissions() || housing->IsInWorkshop()
                    || (indoorHouse = housing->GetCurrentIndoorHouseId().Id) == 0)
                {
                    say("Stand inside a property where you can edit the lighting.");
                    return;
                }
                if (request.TellTriggered && CurrentProperty() != request.Property)
                {
                    say("Room mates brightness only runs while you're inside the property selected for this rule.");
                    return;
                }
                if (pending != null) { say("A housing shortcut is already opening."); return; }
            }
            var brightness = gui.GetAddonByName<AtkUnitBase>(BrightnessWindow);
            if (brightness != null && brightness->IsVisible)
            {
                if (request.BrightnessLevel != null) { say("Close Interior Settings before using a brightness preset."); return; }
                if (HasDialog("SelectYesno")) { say("Finish the game's confirmation first."); return; }
                if (!brightness->IsReady) return;
                if (pending?.Request.Route == Route.Brightness) pending = null;
                if (pending != null) return;
                brightness->Close(true);
                CloseHousingAfterAccess(client.TerritoryType);
                return;
            }
        }

        if (request.Route == Route.Access && !CanControl(request.Property))
        {
            say($"Couldn't find that property on your home world, or housing controls aren't available here.");
            return;
        }

        if (pending != null) { say("A housing shortcut is already opening."); return; }
        var brightnessFromOpenHousing = request.Route == Route.Brightness && HasDialog("HousingMenu");
        if ((!brightnessFromOpenHousing && HasDialog("HousingMenu")) || HasDialog(BrightnessWindow) || HasDialog("HousingSelectHouse") || HasDialog("HousingSubmenu") || HasDialog("HousingSubMenu") || HasDialog("SelectString") || HasDialog("SelectIconString") || HasDialog("SelectYesno") || HasDialog("HousingConfig"))
        {
            say("Close the current game dialog first.");
            return;
        }

        if (data.Language != Dalamud.Game.ClientLanguage.English)
        {
            say("This preview uses English menu labels only. You can still type /housing manually.");
            return;
        }

        if (brightnessFromOpenHousing)
        {
            pending = new(request, client.TerritoryType, Environment.TickCount64 + 3500, Step.Housing, IndoorHouse: indoorHouse);
            return;
        }

        if (housingCommand == null)
        {
            var matches = data.GetExcelSheet<MainCommand>()
                .Where(row => string.Equals(row.Name.ToString(), "Housing", StringComparison.Ordinal))
                .Select(row => row.RowId).Take(2).ToArray();
            if (matches.Length != 1) { say("Couldn't find Housing in the game menu. Try /housing."); return; }
            housingCommand = matches[0];
        }

        var ui = UIModule.Instance();
        if (ui == null || !ui->IsMainCommandUnlocked(housingCommand.Value))
        {
            say("Housing settings aren't available right now.");
            return;
        }

        pending = new(request, client.TerritoryType, Environment.TickCount64 + 3500, Step.Housing, IndoorHouse: indoorHouse);
        ui->ExecuteMainCommand(housingCommand.Value);
    }

    private bool HasDialog(string name) => gui.GetAddonByName(name).IsVisible;

    private void OnUpdate(IFramework _)
    {
        if (pending is { } current && !enabled(current.Request)) { pending = null; return; }
        if (pending != null) Guard(Advance);
    }

    private void Advance()
    {
        var nav = pending;
        if (nav == null) return;
        if (!client.IsLoggedIn || client.TerritoryType != nav.Territory ||
            HasDialog("SelectYesno") || HasDialog("SelectIconString"))
        {
            pending = null;
            return;
        }
        if (Environment.TickCount64 >= nav.Deadline)
        {
            pending = null;
            var stoppedAt = FocusedAddon();
            log.Information("JTweaks timed out at {Step}; focused={Focused}; values={Values}; HousingConfig={Config}.",
                nav.Step, stoppedAt == null ? "(none)" : stoppedAt->NameString,
                stoppedAt == null ? 0 : stoppedAt->AtkValuesCount, HasDialog("HousingConfig"));
            say(nav.Request.Route == Route.Brightness
                ? nav.Request.BrightnessLevel is null
                    ? "Couldn't open Interior Settings. You can still select it from Housing."
                    : nav.ApplySent ? "Couldn’t confirm the brightness change. Check Interior Settings." : "Couldn’t apply the preset. Use Interior Settings to set it manually."
                : $"Stopped at {Routes.StepName(nav.Step)} for {Routes.PropertyName(nav.Request.Property)}. Nothing changed.");
            return;
        }

        if (nav.Step == Step.BrightnessDialog)
        {
            if (nav.Request.BrightnessLevel is { } level) SetBrightness(nav, level);
            else if (HasDialog(BrightnessWindow)) pending = null;
            return;
        }

        if (nav.Step == Step.AccessDialog)
        {
            if (nav.ConfigAddress != 0) ApplyGuestAccess(nav);
            return;
        }

        var menuVisible = HasDialog("HousingMenu");
        var selectVisible = HasDialog("SelectString");
        var submenuVisible = HasDialog("HousingSubmenu") || HasDialog("HousingSubMenu");
        var addonName = Routes.ChoiceAddon(nav.Step, menuVisible, selectVisible, submenuVisible);
        var focused = FocusedAddon();
        var focusedName = focused == null ? "" : focused->NameString;
        var nativeEstateMenu = Routes.IsEstateChoiceWindow(nav.Step, focusedName);

        var addon = nativeEstateMenu ? focused
            : addonName is null ? null : gui.GetAddonByName<AtkUnitBase>(addonName);
        if (addon == null || !addon->IsVisible || !addon->IsReady) return;

        string[] labels;
        if (nativeEstateMenu)
        {
            addonName = focusedName;
            labels = ReadChoiceValues(addon);
            if (Routes.FindChoice(nav.Request, nav.Step, labels) < 0)
                labels = ReadChoiceList(addon);
        }
        else
        {
            var popup = ((AddonSelectString*)addon)->PopupMenu;
            if (popup.EntryNames == null || popup.EntryCount is < 1 or > 32) return;
            labels = new string[popup.EntryCount];
            for (var i = 0; i < labels.Length; ++i)
            {
                var entry = (nint)popup.EntryNames[i].Value;
                labels[i] = entry == 0 ? "" : MemoryHelper.ReadSeStringNullTerminated(entry).TextValue;
            }
        }

        if (nav.Previous != null && labels.SequenceEqual(nav.Previous)) return;
        var index = Routes.FindChoice(nav.Request, nav.Step, labels);
        if (index < 0) return;

        pending = nav.Request.Route == Route.Brightness
            ? nav with { Step = Step.BrightnessDialog, Deadline = Environment.TickCount64 + 3500 }
            : nav with { Step = nav.Step + 1, Previous = labels, Deadline = Environment.TickCount64 + 3500 };

        // Match a native SelectString choice, including the close/update flag.
        var value = default(AtkValue);
        value.SetInt(index);
        var accepted = addon->FireCallback(1, &value, true);
        log.Information("JTweaks selected a validated housing option at {Step} in {Addon}; callback result={Accepted}.", nav.Step, addonName ?? "(unknown)", accepted);
    }

    private void SetBrightness(Navigation nav, int level)
    {
        var housing = HousingManager.Instance();
        if (housing == null || !housing->IsInside() || housing->IsInWorkshop() || !housing->HasHousePermissions()
            || housing->GetCurrentIndoorHouseId().Id != nav.IndoorHouse)
        {
            pending = null;
            say("The room or your housing permissions changed. Stopped the brightness shortcut.");
            return;
        }

        var addon = gui.GetAddonByName<AtkUnitBase>(BrightnessWindow);
        if (nav.ApplySent)
        {
            if ((addon == null || !addon->IsVisible) && housing->GetBrightness() == level)
            {
                pending = null;
                CloseHousingAfterAccess(nav.Territory);
                say($"Brightness set to {level}.");
            }
            return;
        }
        if (addon == null || !addon->IsVisible || !addon->IsReady) return;
        if (nav.DimmingAddress != 0 && nav.DimmingAddress != (nint)addon)
        {
            pending = null;
            return;
        }
        if (!TryFindBrightnessControls(addon, out var slider, out var apply, out var click))
        {
            pending = null;
            var missing = slider == null ? "slider" : apply == null ? "Confirm button" : "Confirm button action";
            log.Information("XIVKit brightness control not recognized: {Control}.", missing);
            say($"Couldn't recognize the brightness {missing}. Interior Settings was left open.");
            return;
        }

        if (nav.SliderTarget is not { } target)
        {
            var current = housing->GetBrightness();
            var step = Routes.BrightnessSliderTarget(current, slider->Value, level);
            if (step is null)
            {
                pending = null;
                say("Couldn't verify the brightness slider. Interior Settings was left open.");
                return;
            }
            if (current == level)
            {
                pending = null;
                if (addon->Close(false)) CloseHousingAfterAccess(nav.Territory);
                say($"Brightness was already {level}.");
                return;
            }
            pending = nav with { DimmingAddress = (nint)addon, SliderTarget = step,
                Deadline = Environment.TickCount64 + 3500 };
            // Use the native slider event so the game's normal preview and Confirm logic run.
            slider->SetValue(step.Value, true);
            return;
        }

        if (slider->Value != target || !apply->IsEnabled) return;
        pending = nav with { ApplySent = true, Deadline = Environment.TickCount64 + 3500 };
        var data = default(AtkEventData);
        var evt = *click;
        addon->ReceiveEvent(AtkEventType.ButtonClick, (int)evt.Param, &evt, &data);
    }

    private static bool TryFindBrightnessControls(AtkUnitBase* addon,
        out AtkComponentSlider* slider, out AtkComponentButton* apply, out AtkEvent* click)
    {
        slider = null;
        apply = null;
        click = null;
        var nodes = addon->UldManager.NodeList;
        var count = addon->UldManager.NodeListCount;
        if (nodes == null || count is < 1 or > 256) return false;
        for (var i = 0; i < count; ++i)
        {
            var node = nodes[i];
            if (node == null || (ushort)node->Type < 1000 || !node->IsVisible()) continue;
            var component = ((AtkComponentNode*)node)->Component;
            if (component == null || component->OwnerNode != (AtkComponentNode*)node) continue;
            switch (component->GetComponentType())
            {
                case ComponentType.Slider:
                    var candidate = (AtkComponentSlider*)component;
                    if (candidate->MinValue != 0 || candidate->MaxValue != 5) continue;
                    if (slider != null) return false;
                    slider = candidate;
                    break;
                case ComponentType.Button:
                    var button = (AtkComponentButton*)component;
                    if (button->ButtonTextNode == null || button->ButtonTextNode->NodeText.ToString().Trim() is not ("Confirm" or "Apply"))
                        continue;
                    if (apply != null) return false;
                    apply = button;
                    var evt = node->AtkEventManager.Event;
                    for (var j = 0; evt != null && j < 32; ++j, evt = evt->NextEvent)
                    {
                        if (evt->State.EventType != AtkEventType.ButtonClick || evt->Listener != &addon->AtkEventListener)
                            continue;
                        if (click != null) return false;
                        click = evt;
                    }
                    break;
            }
        }
        return slider != null && apply != null && click != null;
    }

    private static string[] ReadChoiceValues(AtkUnitBase* addon)
    {
        const int CountSlot = 3;
        const int FirstChoiceSlot = 7;
        var values = addon->AtkValues;
        if (values == null || addon->AtkValuesCount <= FirstChoiceSlot) return [];
        var count = values[CountSlot].Type switch
        {
            AtkValueType.Int => values[CountSlot].Int,
            AtkValueType.UInt when values[CountSlot].UInt <= 32 => (int)values[CountSlot].UInt,
            _ => 0
        };
        if (count is < 1 or > 32 || addon->AtkValuesCount < FirstChoiceSlot + count) return [];
        var labels = new string[count];
        for (var i = 0; i < count; ++i)
        {
            var value = values[FirstChoiceSlot + i];
            if (value.Type is not (AtkValueType.String or AtkValueType.ConstString or AtkValueType.ManagedString)) return [];
            var entry = (nint)value.String.Value;
            if (entry == 0) return [];
            labels[i] = MemoryHelper.ReadSeStringNullTerminated(entry).TextValue;
        }
        return labels;
    }

    private static string[] ReadChoiceList(AtkUnitBase* addon)
    {
        var list = addon->GetComponentListById(3);
        if (list == null) return [];
        var count = list->GetItemCount();
        if (count is < 1 or > 32) return [];
        var labels = new string[count];
        for (var i = 0; i < count; ++i)
        {
            var item = list->GetItemRenderer(i);
            if (item == null || item->ButtonTextNode == null) return [];
            labels[i] = item->ButtonTextNode->NodeText.ToString();
        }
        return labels;
    }

    private static AtkUnitBase* FocusedAddon()
    {
        var stage = AtkStage.Instance();
        var manager = stage == null ? null : stage->RaptureAtkUnitManager;
        return manager == null ? null : manager->AtkUnitManager.FocusedAddon;
    }

    private void ConfigOpened(AddonEvent _, AddonArgs args)
    {
        Guard(() =>
        {
            var nav = pending;
            if (nav == null || !enabled(nav.Request) || nav.Step != Step.AccessDialog || nav.ConfigAddress != 0 ||
                client.TerritoryType != nav.Territory || Environment.TickCount64 >= nav.Deadline ||
                args is not AddonSetupArgs setup) return;

            var input = (AtkValue*)setup.AtkValues;
            if (setup.AtkValueCount < 2 || input == null || input[1].Type != AtkValueType.UInt || input[1].UInt > 3)
            {
                pending = null;
                say("Guest access is open, but its settings weren't recognized. Nothing changed.");
                return;
            }
            pending = nav with { ConfigAddress = args.Addon.Address, ConfigMask = input[1].UInt };
        });
    }

    private void ApplyGuestAccess(Navigation nav)
    {
        var addon = gui.GetAddonByName<AtkUnitBase>("HousingConfig");
        if (addon == null || (nint)addon != nav.ConfigAddress || !addon->IsVisible || !addon->IsReady) return;
        pending = null;
        if (!CanControl(nav.Request.Property)) { say("Housing controls are no longer available. Nothing changed."); return; }

        var target = Routes.PropertyName(nav.Request.Property);
        var desired = Routes.DesiredMask(nav.ConfigMask, nav.Request.Intent);
        if (desired is null) { say("Didn't recognize the guest access settings. Nothing changed."); return; }
        var state = (desired.Value & 1u) == 0 ? "locked" : "unlocked";
        if (desired.Value == nav.ConfigMask)
        {
            if (addon->Close(false)) CloseHousingAfterAccess(nav.Territory);
            say($"{target} was already {state}.");
            return;
        }

        // Send one standard Apply through the guest-access dialog, preserving estate teleport permission.
        Span<AtkValue> apply = stackalloc AtkValue[5];
        apply.Clear();
        apply[0].SetInt(0);
        apply[1].SetUInt(desired.Value);
        bool accepted;
        fixed (AtkValue* values = apply) accepted = addon->FireCallback((uint)apply.Length, values, true);
        if (!accepted)
        {
            say($"The game didn't accept the guest-access request for {target}. The menu was left open.");
            return;
        }
        CloseHousingAfterAccess(nav.Territory);
        say($"Requested {state} guest access for {target}. Check the game's notice to confirm.");
    }

    private void CloseHousingAfterAccess(uint territory)
    {
        _ = framework.RunOnTick(() => Guard(() =>
        {
            // Let the game finish the Apply/close first. Do not dismiss an error or confirmation.
            if (!client.IsLoggedIn || client.TerritoryType != territory || pending != null ||
                HasDialog("HousingConfig") || HasDialog(BrightnessWindow) || HasDialog("SelectYesno")) return;
            var agents = AgentModule.Instance();
            if (agents == null) return;
            var housing = agents->GetAgentByInternalId(AgentId.Housing);
            if (housing != null) housing->Hide();
        }), delayTicks: 1, cancellationToken: stop.Token);
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception ex)
        {
            pending = null;
            log.Warning(ex, "JTweaks housing shortcut stopped.");
            say("The shortcut stopped. Use the normal Housing menu.");
        }
    }

    public void Dispose()
    {
        framework.Update -= OnUpdate;
        lifecycle.UnregisterListener(ConfigOpened);
        stop.Cancel();
        stop.Dispose();
        pending = null;
    }
}
