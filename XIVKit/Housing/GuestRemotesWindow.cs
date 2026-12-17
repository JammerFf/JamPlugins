using System.Diagnostics;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;

namespace JTweaks.Housing;

internal sealed class GuestRemotesWindow(
    KitConfiguration configuration, List<GuestRemoteProfile> remotes, IFramework framework,
    IPlayerState player, Func<bool> saveSettings, Action<string> print)
{
    private readonly Dictionary<GuestRemoteProfile, GuestRemoteWindow> windows = new();
    private bool overviewOpen;
    private GuestRemoteProfile? renameTarget;
    private GuestRemoteProfile? deleteTarget;
    private string name = "";
    private string status = "";
    private int nextWindowId;
    private long? lastClick;

    internal void ToggleOverview()
    {
        if (!CheckEnabled()) return;
        overviewOpen = !overviewOpen;
        if (!overviewOpen) ResetEditor();
    }

    internal void OpenNamed(string name)
    {
        if (!CheckEnabled()) return;
        if (GuestRemoteProfiles.Find(remotes, name) is { } profile) Open(profile);
        else
        {
            overviewOpen = true;
            print("No Guest Remote with that name. Open /xivkit guest to see your remotes.");
        }
    }

    private bool CheckEnabled()
    {
        if (configuration.GuestRemoteEnabled) return true;
        print("Guest Remote is off. Turn it on in /xivkit.");
        return false;
    }

    private void Open(GuestRemoteProfile profile)
    {
        if (!windows.TryGetValue(profile, out var window))
        {
            window = new(profile, ++nextWindowId, framework, player, saveSettings,
                () => configuration.GuestRemoteEnabled, TryStartSend);
            windows.Add(profile, window);
        }
        window.Show();
    }

    private bool TryStartSend()
    {
        if (!configuration.GuestRemoteEnabled) return false;
        if (lastClick is { } previous && Stopwatch.GetElapsedTime(previous).TotalSeconds < 2)
            return false;
        lastClick = Stopwatch.GetTimestamp();
        return true;
    }

    internal void Hide()
    {
        overviewOpen = false;
        ResetEditor();
        foreach (var window in windows.Values) window.Hide();
    }

    internal void Dispose()
    {
        Hide();
        foreach (var window in windows.Values) window.Dispose();
        windows.Clear();
    }

    internal void Draw()
    {
        if (!configuration.GuestRemoteEnabled) return;
        if (overviewOpen) DrawOverview();
        foreach (var window in windows.Values) window.Draw();
    }

    private void DrawOverview()
    {
        var scale = Math.Max(0.75f, ImGui.GetFontSize() / 14f);
        ImGui.SetNextWindowSize(new Vector2(640, 345) * scale, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new Vector2(455, 245) * scale, new Vector2(float.MaxValue, float.MaxValue));
        if (ImGui.Begin("Guest Remotes###XIVKitGuestRemotesOverview", ref overviewOpen))
        {
            ImGui.TextWrapped("Open any saved remote here or with /xivkit guest <name> (no quotes). Opening a remote never sends a tell.");
            ImGui.Spacing();

            if (remotes.Count == 0) ImGui.TextDisabled("No remotes yet. Add one below.");
            else DrawTable(scale);

            ImGui.Spacing();
            ImGui.Separator();
            ImGui.TextUnformatted(renameTarget is null ? "New remote" : "Rename remote");
            ImGui.InputText("Name", ref name, GuestRemoteProfiles.MaxNameLength + 1);
            var atLimit = renameTarget is null && remotes.Count >= GuestRemoteProfiles.MaxRemotes;
            ImGui.BeginDisabled(atLimit);
            if (ImGui.Button(renameTarget is null ? "Add remote" : "Save name"))
                SaveName();
            ImGui.EndDisabled();
            if (renameTarget is not null)
            {
                ImGui.SameLine();
                if (ImGui.Button("Cancel")) ResetEditor();
            }
            if (atLimit) ImGui.TextDisabled($"Maximum of {GuestRemoteProfiles.MaxRemotes} remotes.");
            if (status.Length > 0) ImGui.TextWrapped(status);

            if (ImGui.BeginPopupModal("Delete remote?###XIVKitGuestRemove", ImGuiWindowFlags.AlwaysAutoResize))
            {
                ImGui.TextWrapped("Delete this remote and its saved button settings?");
                if (ImGui.Button("Delete"))
                {
                    if (deleteTarget is { } removed)
                    {
                        if (windows.Remove(removed, out var window)) window.Dispose();
                        remotes.Remove(removed);
                        if (ReferenceEquals(renameTarget, removed)) ResetEditor();
                        status = saveSettings() ? "" : "Deleted for this session only.";
                    }
                    deleteTarget = null;
                    ImGui.CloseCurrentPopup();
                }
                ImGui.SameLine();
                if (ImGui.Button("Cancel"))
                {
                    deleteTarget = null;
                    ImGui.CloseCurrentPopup();
                }
                ImGui.EndPopup();
            }
        }
        ImGui.End();
        if (!overviewOpen) ResetEditor();
    }

    private void DrawTable(float scale)
    {
        GuestRemoteProfile? remove = null;
        var height = ImGui.GetFrameHeightWithSpacing() * (Math.Min(remotes.Count, 5) + 1) + 4 * scale;
        if (!ImGui.BeginTable("###XIVKitGuestRemotes", 3,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.ScrollY,
            new Vector2(0, height))) return;
        ImGui.TableSetupColumn("Command");
        ImGui.TableSetupColumn("Mode");
        ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed, 185 * scale);
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableHeadersRow();
        for (var index = 0; index < remotes.Count; index++)
        {
            var profile = remotes[index];
            ImGui.PushID(index);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextUnformatted($"/xivkit guest {profile.Name}");
            if (ImGui.IsItemHovered()) ImGui.SetTooltip($"/xivkit guest {profile.Name}");
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(profile.UseShared ? "Shared" : "Individual");
            ImGui.TableNextColumn();
            if (ImGui.SmallButton("Open")) Open(profile);
            ImGui.SameLine();
            if (ImGui.SmallButton("Rename"))
            {
                renameTarget = profile;
                name = profile.Name;
                status = "";
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("Delete")) remove = profile;
            ImGui.PopID();
        }
        ImGui.EndTable();
        if (remove is not null)
        {
            deleteTarget = remove;
            ImGui.OpenPopup("Delete remote?###XIVKitGuestRemove");
        }
    }

    private void SaveName()
    {
        var candidate = name.Trim();
        if (!GuestRemoteProfiles.IsName(candidate))
        {
            status = GuestRemoteProfiles.NameHint;
            return;
        }
        if (!GuestRemoteProfiles.NameAvailable(remotes, candidate, renameTarget))
        {
            status = "A remote already uses that name.";
            return;
        }
        if (renameTarget is { } profile) profile.Name = candidate;
        else
        {
            if (remotes.Count >= GuestRemoteProfiles.MaxRemotes) return;
            profile = new() { Name = candidate };
            remotes.Add(profile);
            Open(profile);
        }
        ResetEditor();
        status = saveSettings() ? "" : "Name changed for this session only.";
    }

    private void ResetEditor()
    {
        renameTarget = null;
        deleteTarget = null;
        name = "";
        status = "";
    }
}
