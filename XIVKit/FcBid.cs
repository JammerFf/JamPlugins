using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System.Text.RegularExpressions;

namespace JTweaks;

internal unsafe sealed class FcBid : IDisposable
{
    private readonly IAddonLifecycle lifecycle;
    private readonly Func<bool> enabled;
    private readonly IPluginLog log;
    private readonly IGameGui gui;
    private string status = "Waiting for a lottery dialog.";
    internal string Status
    {
        get => status;
        private set
        {
            if (status == value) return;
            status = value;
            log.Information("[FC lottery] {Stage}", value);
        }
    }
    private readonly HashSet<nint> pending = new();

    internal FcBid(IAddonLifecycle lifecycle, IGameGui gui, IPluginLog log, Func<bool> enabled)
    {
        this.lifecycle = lifecycle;
        this.log = log;
        this.gui = gui;
        lifecycle.RegisterListener(AddonEvent.PostSetup, Observe);
        this.enabled = enabled;
        foreach (var name in new[] { "SelectYesno", "SelectYesNoTextScroll", "CheckBoxDialog", "CheckBoxDialogue", "HousingSignBoard" })
        {
            lifecycle.RegisterListener(AddonEvent.PostSetup, name, Open);
            lifecycle.RegisterListener(AddonEvent.PreDraw, name, Draw);
            lifecycle.RegisterListener(AddonEvent.PreFinalize, name, Close);
        }
    }

    private void Observe(AddonEvent type, AddonArgs args)
    {
        if (!enabled() || !gui.GetAddonByName("HousingSignBoard").IsVisible) return;
        if (Regex.IsMatch(args.AddonName, @"^[A-Za-z0-9_]{1,48}$"))
            log.Information("[FC lottery] Placard UI opened {Window}", args.AddonName);
    }

    private void Open(AddonEvent type, AddonArgs args)
    {
        if (!enabled()) return;
        pending.Add(args.Addon.Address);
        Status = args.AddonName + " opened. Looking for FC deposit.";
    }

    private void Close(AddonEvent type, AddonArgs args) => pending.Remove(args.Addon.Address);

    internal static bool Matches(string prompt) => Regex.IsMatch(prompt,
        @"^Do you wish to deposit (?:[1-9][0-9]{0,2}(?:,[0-9]{3})+|[1-9][0-9]*) gil to enter the lottery for this free company plot\? Please note that you may only enter the lottery for one plot of land during each lottery period\.");

    private static string Text(AtkTextNode* node) => node == null ? "" :
        Regex.Replace(Dalamud.Game.Text.SeStringHandling.SeString.Parse(node->NodeText.AsSpan()).TextValue, @"\s+", " ").Trim();

    private void Draw(AddonEvent type, AddonArgs args)
    {
        if (!pending.Contains(args.Addon.Address) || !enabled()) return;
        var unit = (AtkUnitBase*)args.Addon.Address;
        if (unit == null || !unit->IsVisible) return;
        AtkComponentCheckBox* check = null;
        AtkComponentButton* confirm = null;
        var matched = false;

        var rejected = false;
        void Scan(AtkUldManager* layout, int depth)
        {
            if (depth > 4 || layout->NodeList == null) return;
            for (var i = 0; i < layout->NodeListCount; i++)
            {
                var node = layout->NodeList[i];
                if (node == null || !node->IsVisible()) continue;
                if (node->Type == NodeType.Text)
                {
                    var text = Text((AtkTextNode*)node);
                    if (!text.StartsWith("Do you wish to deposit", StringComparison.Ordinal)) continue;
                    if (Matches(text)) matched = true;
                    else rejected = true;
                }
                else if ((int)node->Type >= 1000)
                {
                    var box = node->GetAsAtkComponentCheckBox();
                    if (box != null && Text(box->ButtonTextNode) == "I understand and wish to proceed.")
                        check = box;
                    var button = node->GetAsAtkComponentButton();
                    if (button != null && Text(button->ButtonTextNode) == "Confirm")
                        confirm = button;
                    var component = node->GetAsAtkComponentNode()->Component;
                    if (component != null) Scan(&component->UldManager, depth + 1);
                }
            }
        }

        Scan(&unit->UldManager, 0);
        if (rejected)
        {
            Status = args.AddonName + " skipped a different deposit prompt.";
            pending.Remove(args.Addon.Address);
            return;
        }
        if (!matched)
        {
            if (check != null || confirm != null)
                Status = args.AddonName + " controls found. Waiting for FC text.";
            return;
        }
        if (check == null || confirm == null)
        {
            Status = $"{args.AddonName} FC prompt found. Checkbox: {check != null}, Confirm: {confirm != null}.";
            return;
        }
        Status = args.AddonName + " waiting for Confirm click event.";
        for (var evt = confirm->OwnerNode->AtkResNode.AtkEventManager.Event; evt != null; evt = evt->NextEvent)
        {
            if (evt->State.EventType != AtkEventType.ButtonClick || evt->Listener != &unit->AtkEventListener) continue;
            pending.Remove(args.Addon.Address);
            check->SetChecked(true);
            confirm->OwnerNode->AtkResNode.NodeFlags |= NodeFlags.Enabled;
            AtkEventData data = default;
            var click = *evt;
            Status = args.AddonName + " sent Confirm.";
            click.Listener->ReceiveEvent(AtkEventType.ButtonClick, (int)click.Param, &click, &data);
            return;
        }
    }

    public void Dispose()
    {
        lifecycle.UnregisterListener(Observe);
        lifecycle.UnregisterListener(Open);
        lifecycle.UnregisterListener(Draw);
        lifecycle.UnregisterListener(Close);
    }
}
