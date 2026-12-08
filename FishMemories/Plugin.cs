using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace FishMemories;

public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/fishies";
    [PluginService] internal static IDalamudPluginInterface Interface { get; private set; } = null!;
    [PluginService] internal static ICommandManager Commands { get; private set; } = null!;
    [PluginService] internal static IPluginLog Log { get; private set; } = null!;
    [PluginService] internal static IGameGui Gui { get; private set; } = null!;
    [PluginService] internal static IObjectTable Objects { get; private set; } = null!;
    [PluginService] internal static IClientState Client { get; private set; } = null!;
    [PluginService] internal static ICondition Conditions { get; private set; } = null!;

    [PluginService] internal static IDataManager GameData { get; private set; } = null!;

    private readonly WindowSystem windows = new("FishMemoriesSharingPreview");
    private readonly PlaqueWindow plaque;
    private readonly bool ownsCommand;

    public Plugin()
    {
        var config = Path.Combine(Interface.GetPluginConfigDirectory(), "preview-only");
        plaque = new PlaqueWindow(new AquariumCatalog(config), Log,
            path => new AquariumPlacement(path, Gui, Objects, Client, Conditions, Log));
        windows.AddWindow(plaque);
        ownsCommand = Commands.AddHandler(Command, new CommandInfo((_, _) => Open())
            { HelpMessage = "Open Fishies and manage your aquarium plaques." });
        if (!ownsCommand)
            Log.Warning($"{Command} is already in use. Open this plugin from the Dalamud plugin list instead.");
        Interface.UiBuilder.Draw += Draw;
        Interface.UiBuilder.OpenMainUi += Open;
        Interface.UiBuilder.OpenConfigUi += Open;
    }

    private void Draw()
    {
        windows.Draw();
        plaque.DrawOverlays(Objects, Client, Conditions);
    }

    private void Open() => plaque.IsOpen = true;

    public void Dispose()
    {
        Interface.UiBuilder.Draw -= Draw;
        Interface.UiBuilder.OpenMainUi -= Open;
        Interface.UiBuilder.OpenConfigUi -= Open;
        if (ownsCommand) Commands.RemoveHandler(Command);
        windows.RemoveAllWindows();
    }
}

internal sealed class PlaqueWindow : Window
{
    private const string StagehandRepo = "https://github.com/universalconquistador/Stagehand/releases/latest/download/repo.json";
    private double repoCopiedUntil;
    private readonly AquariumCatalog catalog;
    private readonly IPluginLog log;
    private readonly Func<string, AquariumPlacement> createPlacement;
    private readonly List<Tank> tanks = [];
    private string physicalStatus = "";
    private bool stagehandUnavailable;
    private bool useFishiesPlacement;
    private int plaqueTabFrame = -1;
    private int selected;
    private bool canEditCatalog = true;
    private int editorMode;
    private string aquariumName = "", catalogStatus = "";

    private sealed class Tank
    {
        public AquariumInfo Info;
        public readonly AquariumPlacement Placement;
        public readonly PlaqueStore Store;
        public List<FishMemory> Entries = [];
        public string[] OverlayLines = ["No fish memories yet"];

        public Guid? Editing;
        public bool CanSave = true;
        public string Nickname = "", Giver = "", Memory = "", Status = "";

        public Tank(AquariumInfo info, AquariumPlacement placement, PlaqueStore store, IPluginLog log)
        {
            (Info, Placement, Store) = (info, placement, store);
            try { Entries = store.Load(); Refresh(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                CanSave = false;
                Status = "Could not read this aquarium's fish list. Its file was left untouched.";
                OverlayLines = ["Fish memories unavailable"];
                log.Error(ex, "Could not load an aquarium's fish memories.");
            }
        }

        public void Refresh() => OverlayLines = Entries.Count == 0 ? ["No fish memories yet"] :
            Entries.Take(3).Select(e => Short(e.Nickname, 30))
                .Concat(Entries.Count > 3 ? [$"+ {Entries.Count - 3} more in /this aquarium"] : Array.Empty<string>()).ToArray();

        public void ClearDraft()
        {
            Editing = null;
            Nickname = Giver = Memory = Status = "";
        }
    }

    private static string Short(string value, int length) =>
        new StringInfo(value).LengthInTextElements > length
            ? new StringInfo(value).SubstringByTextElements(0, length - 1) + "..."
            : value;

    public PlaqueWindow(AquariumCatalog catalog, IPluginLog log, Func<string, AquariumPlacement> createPlacement)
        : base("Fishies###FishMemoriesSharingPreviewPlaque")
    {
        this.catalog = catalog;
        this.log = log;
        this.createPlacement = createPlacement;
        Size = new Vector2(460, 420);
        SizeCondition = ImGuiCond.FirstUseEver;
        List<AquariumInfo> initial;
        try { initial = catalog.Load(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            initial = [AquariumCatalog.First];
            canEditCatalog = false;
            catalogStatus = "Could not read the aquarium list. The original tank is still available.";
            log.Error(ex, "Could not load the aquarium list.");
        }
        foreach (var descriptor in initial) tanks.Add(Create(descriptor));
    }

    private Tank Create(AquariumInfo info) => new(info,
        createPlacement(catalog.AnchorPath(info.Id)), new PlaqueStore(catalog.FishPath(info.Id)), log);

    public void DrawOverlays(IObjectTable objects, IClientState client, ICondition condition)
    {
        var tank = tanks[selected];
        if (!IsOpen || plaqueTabFrame != ImGui.GetFrameCount())
        {
            if (tank.Placement.IsPlacing) tank.Placement.Cancel();
            return;
        }
        if (!tank.Placement.IsPlacing) return;
        var room = AquariumPlacement.CurrentRoom(objects, client, condition);
        tank.Placement.DrawOverlay(tank.Info.HideNameOnPlaque ? null : tank.Info.Name,
            tank.OverlayLines, room, objects.LocalPlayer?.Position);
    }

    public override void Draw()
    {

        if (ImGui.BeginCombo("Aquarium", tanks[selected].Info.Name))
        {
            for (var i = 0; i < tanks.Count; i++)
            {
                ImGui.PushID(tanks[i].Info.Id.ToString("N"));
                if (ImGui.Selectable(tanks[i].Info.Name, i == selected))
                {
                    if (i != selected)
                    {
                        tanks[selected].Placement.Cancel();
                        physicalStatus = "";
                    }
                    selected = i;
                    editorMode = 0;
                    catalogStatus = "";
                }
                ImGui.PopID();
            }
            ImGui.EndCombo();
        }

        if (canEditCatalog)
        {
            if (ImGui.Button("Add aquarium"))
            {
                editorMode = 1;
                aquariumName = "";
                catalogStatus = "";
            }
            ImGui.SameLine();
            if (ImGui.Button("Rename aquarium"))
            {
                editorMode = 2;
                aquariumName = tanks[selected].Info.Name;
                catalogStatus = "";
            }
            if (editorMode != 0)
            {
                ImGui.InputText("Aquarium name", ref aquariumName, 193);
                if (ImGui.Button(editorMode == 1 ? "Create aquarium" : "Save name")) SaveAquarium();
                ImGui.SameLine();
                if (ImGui.Button("Cancel")) { editorMode = 0; catalogStatus = ""; }
            }
        }
        if (catalogStatus.Length > 0) ImGui.TextWrapped(catalogStatus);

        var tank = tanks[selected];
        ImGui.PushID(tank.Info.Id.ToString("N"));
        if (ImGui.BeginTabBar("AquariumSections"))
        {
            if (ImGui.BeginTabItem("Fish memories"))
            {
                DrawFish(tank);
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("Stagehand plaque"))
            {
                plaqueTabFrame = ImGui.GetFrameCount();
                tank.Placement.DrawControls();
                if (!tank.Placement.IsPlacing)
                {
                    ImGui.Separator();
                    DrawPhysicalPlaque(tank);
                }
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("Dependencies"))
            {
                DrawDependencies();
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("Instructions"))
            {
                DrawInstructions();
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }
        ImGui.PopID();
    }

    private static void DrawInstructions()
    {
        ImGui.TextWrapped("1. Add fish to your selected aquarium in Fish memories, then click Save.");
        ImGui.Spacing();
        ImGui.TextWrapped("2. Place your plaque in Stagehand plaque, save its position, then click Export room to Stagehand.");
        ImGui.Spacing();
        ImGui.TextWrapped("3. Open Stagehand, fine-tune your plaque, and save your changes.");
        ImGui.Spacing();
        ImGui.TextWrapped("4. To share, create a stage in PlayerSync's Manage Stages menu and upload your Stagehand stage. Friends can click the three dots next to your name, then Find Stages > Subscribe.");
    }

    private void DrawDependencies()
    {
        var stagehand = Plugin.Interface.InstalledPlugins.FirstOrDefault(plugin =>
            string.Equals(plugin.InternalName, "Stagehand", StringComparison.OrdinalIgnoreCase));

        ImGui.TextUnformatted("Stagehand");
        ImGui.TextWrapped("Required for exported plaques. You can save fish memories without it.");

        if (stagehand is { IsLoaded: true })
        {
            ImGui.TextUnformatted("Installed and loaded");
            return;
        }

        if (stagehand is null)
        {
            ImGui.TextUnformatted("Not installed");
            if (ImGui.Button("Copy repo"))
            {
                ImGui.SetClipboardText(StagehandRepo);
                repoCopiedUntil = ImGui.GetTime() + 3;
            }
            if (ImGui.GetTime() < repoCopiedUntil)
            {
                ImGui.SameLine();
                ImGui.TextUnformatted("Copied!");
            }
            ImGui.TextWrapped("Paste the URL in /xlsettings > Experimental > Custom Plugin Repositories. Click + and save, then open the installer.");
        }
        else
        {
            ImGui.TextUnformatted("Installed but not loaded");
            ImGui.TextWrapped("Enable or update Stagehand in the Dalamud plugin installer.");
        }

        if (ImGui.Button("Open installer"))
            Plugin.Interface.OpenPluginInstallerTo(searchText: "Stagehand");
    }

    private void DrawFish(Tank tank)
    {
        if (tank.Entries.Count == 0) ImGui.TextUnformatted("No fish memories in this aquarium yet.");
        foreach (var entry in tank.Entries)
        {
            ImGui.PushID(entry.Id.ToString());
            if (ImGui.Button("Edit"))
            {
                tank.Editing = entry.Id;
                tank.Nickname = entry.Nickname;
                tank.Giver = entry.Giver;
                tank.Memory = entry.Memory;
                tank.Status = "";
            }
            ImGui.SameLine();
            ImGui.TextUnformatted(entry.Nickname + (entry.Giver.Length == 0 ? "" : " | Gift from " + entry.Giver));
            ImGui.PopID();
        }
        ImGui.Separator();
        if (tank.CanSave)
        {
            ImGui.TextUnformatted(tank.Editing.HasValue ? "Edit this memory" : "Add a fish memory");
            ImGui.InputText("Nickname", ref tank.Nickname, 129);
            ImGui.InputText("Gift from", ref tank.Giver, 129);
            ImGui.InputTextMultiline("Memory", ref tank.Memory, 2049, new Vector2(-85, 70));
            if (ImGui.Button("Save")) SaveFish(tank);
            ImGui.SameLine();
            if (ImGui.Button("New fish")) tank.ClearDraft();
        }
        if (tank.Status.Length > 0) ImGui.TextWrapped(tank.Status);
    }

    private void DrawPhysicalPlaque(Tank tank)
    {
        ImGui.BeginDisabled(!canEditCatalog);
        if (ImGui.BeginCombo("Frame", tank.Info.Frame == PlaqueFrame.Wooden ? "Wooden inlay" : "Ornate"))
        {
            if (ImGui.Selectable("Wooden inlay", tank.Info.Frame == PlaqueFrame.Wooden))
                SavePlaqueSettings(tank, tank.Info with { Frame = PlaqueFrame.Wooden });
            if (ImGui.Selectable("Ornate", tank.Info.Frame == PlaqueFrame.Ornate))
                SavePlaqueSettings(tank, tank.Info with { Frame = PlaqueFrame.Ornate });
            ImGui.EndCombo();
        }
        var showName = !tank.Info.HideNameOnPlaque;
        if (ImGui.Checkbox("Show aquarium name on plaque", ref showName))
            SavePlaqueSettings(tank, tank.Info with { HideNameOnPlaque = !showName });
        ImGui.EndDisabled();
        var saved = tank.Placement.SavedAnchor;
        var title = tank.Info.HideNameOnPlaque ? "" : PhysicalPlaque.Clean(tank.Info.Name);
        var names = PhysicalPlaque.Names(tank.Entries.Select(e => e.Nickname));
        var room = AquariumPlacement.CurrentRoom(Plugin.Objects, Plugin.Client, Plugin.Conditions);
        if (saved?.Mount is null)
            ImGui.TextWrapped("Mount on surface and save the plaque position first.");
        else if (room != new AquariumPlacement.RoomKey(saved.Territory, saved.House, saved.Room))
            ImGui.TextWrapped("Enter this aquarium's original room before exporting.");
        else if (names.Length == 0)
            ImGui.TextWrapped("Save at least one fish nickname first.");
        else
        {
            ImGui.TextUnformatted("On the physical plaque:");
            if (title.Length > 0) ImGui.TextUnformatted(title);
            foreach (var name in names) ImGui.TextUnformatted("  " + name);
        }
        ImGui.Separator();
        var roomTanks = room is { } location
            ? tanks.Where(t => t.Placement.SavedAnchor is { Mount: not null } anchor && anchor.IsValid() &&
                anchor.MatchesRoom(location.Territory, location.House, location.Room)).ToArray()
            : [];
        var ready = roomTanks.Where(t => t.Entries.Any(e => PhysicalPlaque.Clean(e.Nickname).Length > 0)).ToArray();
        if (room is not { } currentRoom)
            ImGui.TextWrapped("Enter the room with your aquariums to export its plaques.");
        else if (ready.Length == 0)
            ImGui.TextWrapped("Save a mounted plaque with at least one fish nickname in this room.");
        else
        {
            ImGui.TextWrapped($"Export {ready.Length} {(ready.Length == 1 ? "plaque" : "plaques")} from this room into one Stagehand stage. Gift-givers and memories stay on this PC.");
            if (roomTanks.Any(t => !t.CanSave) || !canEditCatalog)
                ImGui.TextWrapped("A fish list or the aquarium catalog could not be read. The stage was not updated.");
            ImGui.BeginDisabled(roomTanks.Any(t => !t.CanSave) || !canEditCatalog);
            ImGui.Checkbox("Use saved Fishies placements instead of Stagehand edits", ref useFishiesPlacement);
            if (ImGui.Button("Export room to Stagehand (local only)"))
                ExportRoom(currentRoom, ready);
            ImGui.EndDisabled();
        }
        if (ImGui.Button("Open Stagehand"))
            stagehandUnavailable = !Plugin.Commands.ProcessCommand("/stagehand");
        if (stagehandUnavailable)
            ImGui.TextWrapped("Stagehand isn't available. Make sure it's installed and enabled in Dalamud.");
        if (physicalStatus.Length != 0) ImGui.TextWrapped(physicalStatus);
    }


    private void SavePlaqueSettings(Tank tank, AquariumInfo updated)
    {
        if (tank.Info == updated) return;
        try
        {
            catalog.Save(tanks.Select(t => t == tank ? updated : t.Info).ToList());
            tank.Info = updated;
            physicalStatus = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            physicalStatus = "Could not save the plaque setting.";
            log.Error(ex, "Could not save the plaque setting.");
        }
    }

    private void ExportRoom(AquariumPlacement.RoomKey room, Tank[] ready)
    {
        try
        {
            var configDirectory = Path.TrimEndingDirectorySeparator(Plugin.Interface.GetPluginConfigDirectory());
            var configParent = Path.GetDirectoryName(configDirectory)
                ?? throw new IOException("Could not locate Stagehand settings.");
            var stageFolder = PhysicalPlaque.GetStageFolder(Path.Combine(configParent, "Stagehand.json"));
            var plaques = ready.Select(t => new PhysicalPlaque.RoomPlaque(t.Info.Id, t.Placement.SavedAnchor!,
                t.Info.HideNameOnPlaque ? "" : PhysicalPlaque.Clean(t.Info.Name),
                PhysicalPlaque.Names(t.Entries.Select(e => e.Nickname)), t.Info.Frame)).ToArray();
            byte[]? inlay = null;
            if (plaques.Any(p => p.Frame == PlaqueFrame.Wooden))
            {
                var model = Plugin.GameData.GetFile<Lumina.Data.Files.MdlFile>(PhysicalPlaque.Model)
                    ?? throw new InvalidDataException("The installed game model was not found.");
                inlay = WoodenInlay.CanvasOnly(model);
            }
            var stageId = catalog.GetOrCreateRoomStageId(room.Territory, room.House, room.Room);
            var stage = PhysicalPlaque.ExportRoom(stageFolder, stageId, plaques, inlay, useFishiesPlacement);
            physicalStatus = $"Saved {stage}";
            useFishiesPlacement = false;
        }
        catch (InvalidDataException ex)
        {
            physicalStatus = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            JsonException or InvalidOperationException or ArgumentException)
        {
            physicalStatus = "Could not export. Check your saved placements and Stagehand's stage folder.";
            log.Warning("Room plaque export failed ({Type}).", ex.GetType().Name);
        }
    }

    private void SaveAquarium()
    {
        var name = aquariumName.Trim();
        if (name.Length == 0 || name.Contains("##"))
        {
            catalogStatus = "Enter a name without double hash signs.";
            return;
        }
        if (tanks.Where((_, i) => editorMode == 1 || i != selected)
            .Any(t => t.Info.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            catalogStatus = "That aquarium name is already in use.";
            return;
        }

        var next = tanks.Select(t => t.Info).ToList();
        var adding = editorMode == 1;
        var info = adding ? new AquariumInfo(Guid.NewGuid(), name) : tanks[selected].Info with { Name = name };
        if (adding) next.Add(info); else next[selected] = info;
        try { catalog.Save(next); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            catalogStatus = "Could not save your aquarium list.";
            log.Error(ex, "Could not save the aquarium list.");
            return;
        }
        if (adding)
        {
            tanks[selected].Placement.Cancel();
            tanks.Add(Create(info));
            selected = tanks.Count - 1;
            physicalStatus = "";
        }
        else { tanks[selected].Info = info; }
        editorMode = 0;
        catalogStatus = adding ? "Aquarium added. You can place its plaque below." : "Aquarium renamed.";
    }

    private void SaveFish(Tank tank)
    {
        if (string.IsNullOrWhiteSpace(tank.Nickname))
        {
            tank.Status = "Give your fish a nickname first.";
            return;
        }
        var entry = new FishMemory(tank.Editing ?? Guid.NewGuid(), tank.Nickname.Trim(), tank.Giver.Trim(), tank.Memory.Trim());
        var next = tank.Entries.ToList();
        var index = next.FindIndex(x => x.Id == entry.Id);
        if (index < 0) next.Add(entry); else next[index] = entry;
        try
        {
            tank.Store.Save(next);
            tank.Entries = next;
            tank.Refresh();
            tank.ClearDraft();
            tank.Status = "Memory saved on this PC.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            tank.Status = "Couldn't save the memory. Your edits are still here.";
            log.Error(ex, "Could not save Fish Memories.");
        }
    }
}
