using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace JTweaks;

internal unsafe sealed class FcBid : IDisposable
{
    private readonly IAddonLifecycle lifecycle;
    private readonly Func<bool> enabled;

    internal FcBid(IAddonLifecycle lifecycle, Func<bool> enabled)
    {
        this.lifecycle = lifecycle;
        this.enabled = enabled;
        lifecycle.RegisterListener(AddonEvent.PostSetup, "SelectYesno", Open);
    }

    private void Open(AddonEvent type, AddonArgs args)
    {
        if (!enabled()) return;
        var dialog = (AddonSelectYesno*)args.Addon.Address;
        if (dialog == null || dialog->PromptText == null || dialog->ConfirmCheckBox == null ||
            dialog->YesButton == null) return;

        var prompt = dialog->PromptText->NodeText.ToString();
        if (!System.Text.RegularExpressions.Regex.IsMatch(prompt,
            @"^Do you wish to deposit [0-9,]+ gil to enter the lottery for this free company plot\? Please note that you may only enter the lottery for one plot of land during each lottery period\."))
            return;

        dialog->ConfirmCheckBox->SetChecked(true);
        dialog->YesButton->OwnerNode->AtkResNode.NodeFlags |= FFXIVClientStructs.FFXIV.Component.GUI.NodeFlags.Enabled;
        dialog->FireCallbackInt(0);
    }

    public void Dispose() => lifecycle.UnregisterListener(Open);
}
