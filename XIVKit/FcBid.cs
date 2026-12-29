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
    internal string Status { get; private set; } = "Waiting for a lottery dialog.";
    private readonly HashSet<nint> pending = new();

    internal FcBid(IAddonLifecycle lifecycle, Func<bool> enabled)
    {
        this.lifecycle = lifecycle;
        this.enabled = enabled;
        foreach (var name in new[] { "SelectYesno", "SelectYesNoTextScroll", "HousingSignBoard" })
        {
            lifecycle.RegisterListener(AddonEvent.PostSetup, name, Open);
            lifecycle.RegisterListener(AddonEvent.PreDraw, name, Draw);
            lifecycle.RegisterListener(AddonEvent.PreFinalize, name, Close);
        }
    }

    private void Open(AddonEvent type, AddonArgs args)
    {
        if (enabled()) pending.Add(args.Addon.Address);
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
        for (var i = 0; i < unit->UldManager.NodeListCount; i++)
        {
            var node = unit->UldManager.NodeList[i];
            if (node == null || !node->IsVisible()) continue;
            if (node->Type == NodeType.Text)
            {
                var text = Text((AtkTextNode*)node);
                if (text.StartsWith("Do you wish to deposit") && !Matches(text))
                {
                    Status = "Skipped a different deposit prompt.";
                    pending.Remove(args.Addon.Address);
                    return;
                }
                matched |= Matches(text);
            }
            else if ((int)node->Type >= 1000)
            {
                var box = node->GetAsAtkComponentCheckBox();
                if (box != null && Text(box->ButtonTextNode) == "I understand and wish to proceed.")
                    check = box;
                var button = node->GetAsAtkComponentButton();
                if (button != null && Text(button->ButtonTextNode) == "Confirm")
                    confirm = button;
            }
        }
        if (!matched) return;
        Status = args.AddonName + " FC prompt found. Waiting for checkbox and Confirm.";
        if (check == null || confirm == null) return;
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
        lifecycle.UnregisterListener(Open);
        lifecycle.UnregisterListener(Draw);
        lifecycle.UnregisterListener(Close);
    }
}
