using System.Diagnostics;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace JTweaks.Housing;

internal sealed class GuestRemoteWindow(KitConfiguration configuration, IFramework framework,
    IPlayerState player, Func<bool> saveSettings, Action<string> print)
{
    private bool open;
    private bool disposed;
    private int selected;
    private GuestButton? editing;
    private bool editingShared;
    private string sharedRecipient = "";
    private string sharedWord = "";
    private string editLabel = "";
    private string recipient = "";
    private string trigger = "";
    private string status = "";
    private long? lastClick;

    internal void Toggle()
    {
        if (!configuration.GuestRemoteEnabled)
        {
            print("Guest Remote is off. Turn it on in /xivkit.");
            return;
        }
        open = !open;
        editing = null;
        editingShared = false;
        status = "";
    }

    internal void Hide()
    {
        open = false;
        editing = null;
        editingShared = false;
        status = "";
    }

    internal void Dispose()
    {
        disposed = true;
        Hide();
    }

    internal void Draw()
    {
        if (!configuration.GuestRemoteEnabled || !open) return;

        var scale = Math.Max(0.75f, ImGui.GetFontSize() / 14f);
        ImGui.SetNextWindowSize(new Vector2(560, 285) * scale, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new Vector2(415, 205) * scale, new Vector2(float.MaxValue, float.MaxValue));
        if (ImGui.Begin("Guest Remote###XIVKitGuestRemote", ref open))
        {
            var shared = configuration.GuestRemoteUseShared;
            if (ImGui.Checkbox("Use one shared trigger", ref shared))
            {
                configuration.GuestRemoteUseShared = shared;
                editing = null;
                editingShared = false;
                status = saveSettings() ? "" : "Mode changed for this session only.";
            }
            if (shared) DrawSharedSetup();
            else ImGui.TextWrapped("Left-click to send a tell. Right-click any button to set its recipient and trigger.");
            ImGui.Spacing();

            ImGui.TextUnformatted("Brightness");
            for (var level = Routes.FirstBrightnessLevel; level <= Routes.LastBrightnessLevel; ++level)
            {
                ImGui.SameLine();
                if (shared) DrawSharedButton(level.ToString(), level);
                else DrawButton(level.ToString(), GuestTellCommand.BrightnessButton(level));
            }
            ImGui.Separator();
            if (shared)
            {
                DrawSharedButton("Toggle guest access", TriggerFamily.AccessToggle);
                ImGui.TextDisabled("Your friend chooses the property in Room mates.");
            }
            else ImGui.Combo("Property", ref selected, "Select a property\0FC private room\0FC house\0Private house\0Apartment\0");
            if (!shared && selected == 0)
                ImGui.TextDisabled("Choose a property to set up its guest access buttons.");
            else if (!shared)
            {
                var buttons = GuestTellCommand.AccessButtons((Property)(selected - 1));
                DrawButton("Lock guests out", buttons.Lock);
                ImGui.SameLine();
                DrawButton("Allow guests", buttons.Unlock);
            }

            if (shared && editingShared) DrawSharedEditor();
            else if (editing is { } button) DrawEditor(button);
            if (status.Length > 0)
            {
                ImGui.Spacing();
                ImGui.TextWrapped(status);
            }
        }
        ImGui.End();
    }

    private void DrawSharedSetup()
    {
        var saved = configuration.GuestRemoteShared;
        ImGui.TextUnformatted(saved is null ? "No shared trigger set." : $"Send to {saved.Recipient} using {saved.Trigger}");
        ImGui.SameLine();
        if (ImGui.SmallButton("Edit shared setup")) OpenSharedEditor();
    }

    private void OpenSharedEditor()
    {
        if (editingShared) return;
        editingShared = true;
        sharedRecipient = configuration.GuestRemoteShared?.Recipient ?? "";
        sharedWord = configuration.GuestRemoteShared?.Trigger ?? "";
        status = "";
    }

    private void DrawSharedEditor()
    {
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.InputText("Recipient###SharedRecipient", ref sharedRecipient, GuestTellCommand.MaxRecipientLength + 1);
        ImGui.InputText("Trigger word###SharedWord", ref sharedWord, TriggerFamily.MaxWordLength + 1);
        ImGui.TextWrapped("Enter First Last@World and the same word your friend saved in Room mates. No regex markers.");
        if (ImGui.Button("Save shared setup"))
        {
            var setting = new GuestTell { Recipient = sharedRecipient.Trim(' '), Trigger = sharedWord };
            var last = GuestTellCommand.SharedTell(setting, Routes.LastBrightnessLevel);
            if (last is null) status = TriggerFamily.WordHint;
            else if (!GuestTellCommand.TryBuild(last, out _, out var error)) status = error;
            else
            {
                configuration.GuestRemoteShared = setting;
                editingShared = false;
                status = saveSettings() ? "Shared setup saved. No tell was sent." : "Setup changed for this session only.";
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel###SharedCancel")) { editingShared = false; status = ""; }
    }

    private void DrawSharedButton(string label, int level)
    {
        ImGui.PushID(100 + level);
        var setting = GuestTellCommand.SharedTell(configuration.GuestRemoteShared, level);
        var available = GuestTellCommand.TryBuild(setting, out _, out _);
        if (!available) ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
        var activated = ImGui.Button(label);
        if (!available) ImGui.PopStyleColor();
        var editClicked = ImGui.IsItemClicked(ImGuiMouseButton.Right);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(available ? $"Send {setting!.Trigger}. Right-click to edit shared setup." : "Right-click to set up.");
        if (editClicked) OpenSharedEditor();
        else if (activated)
        {
            if (editingShared) status = "Save or cancel the edit before sending.";
            else if (!available) OpenSharedEditor();
            else Send(setting);
        }
        ImGui.PopID();
    }

    private void DrawButton(string label, GuestButton button)
    {
        ImGui.PushID((int)button);
        var saved = configuration.GuestRemoteTells.GetValueOrDefault(button);
        var configured = GuestTellCommand.TryBuild(saved, out _, out _);
        // Keep unconfigured buttons interactive for right-click, but never send from them.
        if (!configured) ImGui.PushStyleColor(ImGuiCol.Text, ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
        var activated = ImGui.Button(label);
        if (!configured) ImGui.PopStyleColor();
        var editClicked = ImGui.IsItemClicked(ImGuiMouseButton.Right);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(configured
                ? $"Send one tell to {saved!.Recipient}. Right-click to edit."
                : "Not set. Right-click to configure.");
        if (editClicked)
        {
            editing = button;
            editLabel = label;
            recipient = saved?.Recipient ?? "";
            trigger = saved?.Trigger ?? "";
            status = "";
        }
        else if (activated)
        {
            if (editing is not null) status = "Save or cancel the edit before sending.";
            else if (!configured) status = "Right-click the button to set it up first.";
            else Send(saved);
        }
        ImGui.PopID();
    }

    private void DrawEditor(GuestButton button)
    {
        ImGui.Spacing();
        ImGui.Separator();
        var brightness = GuestTellCommand.IsBrightnessPreset(button);
        ImGui.TextWrapped(brightness
            ? $"Configure: Brightness {editLabel}"
            : $"Configure: {editLabel} ({Routes.PropertyName(PropertyFor(button))})");
        if (brightness && !configuration.GuestRemoteTells.ContainsKey(button)
            && configuration.GuestRemoteTells.GetValueOrDefault(GuestButton.Brightness) is { } previous
            && ImGui.SmallButton("Copy old brightness setup"))
        {
            recipient = previous.Recipient;
            trigger = previous.Trigger;
        }
        ImGui.InputText("Recipient", ref recipient, GuestTellCommand.MaxRecipientLength + 1);
        ImGui.InputText("Trigger text", ref trigger, GuestTellCommand.MaxTriggerLength + 1);
        ImGui.TextWrapped("Use First Last@World and the exact message your friend expects, without regex markers.");
        if (ImGui.Button("Save"))
        {
            var setting = new GuestTell { Recipient = recipient, Trigger = trigger };
            if (!GuestTellCommand.TryBuild(setting, out _, out var error))
                status = error;
            else
            {
                configuration.GuestRemoteTells[button] = setting;
                editing = null;
                status = saveSettings() ? "Button saved. No tell was sent." : "Button changed for this session only.";
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel")) { editing = null; status = ""; }
        if (editing is not null && configuration.GuestRemoteTells.ContainsKey(button))
        {
            ImGui.SameLine();
            if (ImGui.Button("Clear"))
            {
                configuration.GuestRemoteTells.Remove(button);
                editing = null;
                status = saveSettings() ? "Button cleared." : "Button cleared for this session only.";
            }
        }
    }

    private static Property PropertyFor(GuestButton button) => button switch
    {
        GuestButton.ChamberLock or GuestButton.ChamberUnlock => Property.Chamber,
        GuestButton.FcLock or GuestButton.FcUnlock => Property.Fc,
        GuestButton.PrivateLock or GuestButton.PrivateUnlock => Property.Private,
        GuestButton.ApartmentLock or GuestButton.ApartmentUnlock => Property.Apartment,
        _ => throw new ArgumentOutOfRangeException(nameof(button)),
    };

    private void Send(GuestTell? setting)
    {
        if (!GuestTellCommand.TryBuild(setting, out var command, out var error))
        {
            status = error;
            return;
        }
        if (lastClick is { } previous && Stopwatch.GetElapsedTime(previous).TotalSeconds < 2)
        {
            status = "Wait a moment before sending another tell.";
            return;
        }
        lastClick = Stopwatch.GetTimestamp();
        _ = framework.RunOnTick(() => SubmitTell(command));
    }

    private unsafe void SubmitTell(string command)
    {
        if (disposed || !configuration.GuestRemoteEnabled) return;
        if (!player.IsLoaded)
        {
            status = "Log in to a character before sending a tell.";
            return;
        }
        var ui = UIModule.Instance();
        if (ui == null)
        {
            status = "In-game chat isn't available right now.";
            return;
        }
        var text = Utf8String.FromString(command);
        if (text == null)
        {
            status = "Couldn't prepare the tell.";
            return;
        }
        try
        {
            ui->ProcessChatBoxEntry(text);
            status = "Tell submitted to the game. Check chat for delivery errors.";
        }
        finally
        {
            text->Dtor(true);
        }
    }
}
