using System.Numerics;
using Dalamud.Configuration;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Chat;
using Dalamud.Game.Command;
using Dalamud.Game.Text;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using JTweaks.Housing;
using JTweaks.Friends;
using JTweaks.Display;
using JamsPoseTool;
using JamsOverlayTool;
using JTweaks.Seam;
using JTweaks.Hair;

namespace JTweaks;

public sealed class Plugin : IDalamudPlugin
{
    private const string KitName = "Jam's XIVKit";
    private const string Command = CommandReference.Root;
    private const string HousingDisabled = "Housing is off. Turn it on in /xivkit.";
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commands;
    private readonly IChatGui chat;
    private readonly HousingShortcut housing;
    private readonly PrivateRoomShortcut privateRoom;
    private readonly bool roomCommandRegistered;
    private readonly FcBid bid;
    private readonly GuestRemotesWindow guestRemotes;
    private readonly FriendListWindow friends;
    private readonly ZoneQuantityWindow zoneQuantity;
    private SeamWindow? seamWindow;
    private readonly Func<SeamWindow> createSeamWindow;
    private HairWindow? hairWindow;
    private readonly Func<HairWindow> createHairWindow;
    private PoseWindow? poseWindow;
    private readonly Func<PoseWindow> createPoseWindow;
    private OverlayWindow? overlayWindow;
    private readonly Func<OverlayWindow> createOverlayWindow;
    private CommandInfo? overlayCommand;
    private int overlayPluginStateDirty = 1;
    private bool standaloneOverlayLoaded;
    private const string OverlayCommand = "/jamoverlay";
    private readonly bool poseCommandRegistered;
    private readonly bool friendCommandRegistered;
    private readonly List<GuestRemoteProfile> guestRemoteProfiles;
    private volatile GuestTell[] activeSharedGuestTells = [];
    private readonly KitConfiguration configuration;
    private readonly IPluginLog log;
    private bool kitOpen;
    private bool panelOpen;
    private int selected;
    private bool pickPropertyOnOpen;
    private bool roomMatesOpen;
    private string roomMatesPattern = "";
    private int roomMatesProperty;
    private bool roomMatesShared;
    private readonly List<RoomMatesEntry> roomMatesEntries;
    private volatile RoomMatesRule[] activeRoomMatesRules = [];
    private int roomMatesEditIndex = -1;
    private int roomMatesDeleteIndex = -1;
    private string roomMatesStatus = "";

    public Plugin(IDalamudPluginInterface pluginInterface, ICommandManager commands, IChatGui chat,
        IFramework framework, IGameGui gui, IClientState client, IDataManager data, IPluginLog log, IAddonLifecycle lifecycle, IPlayerState player, ICondition conditions, IObjectTable objects, IGameConfig gameConfig, ISigScanner scanner, ITextureProvider textures, IGameInteropProvider interop, ITargetManager targets)
    {
        this.pluginInterface = pluginInterface;
        this.commands = commands;
        this.chat = chat;
        this.log = log;
        configuration = pluginInterface.GetPluginConfig() as KitConfiguration ?? new();
        createPoseWindow = () => new PoseWindow(pluginInterface, framework, data, scanner, client, objects, configuration, SaveSettings);
        createOverlayWindow = () => new OverlayWindow(pluginInterface, framework, objects, data, textures, log);
        createSeamWindow = () => new SeamWindow(pluginInterface, framework, objects, data, log);
        createHairWindow = () => new HairWindow(pluginInterface, framework, objects, client, data, log, scanner, interop, commands);
        guestRemoteProfiles = GuestRemoteProfiles.Load(configuration.GuestRemotes,
            configuration.GuestRemoteTells, configuration.GuestRemoteUseShared, configuration.GuestRemoteShared);
        configuration.GuestRemotes = guestRemoteProfiles;
        // The profiles own these settings now. Do not retain a stale copy after a remote is deleted.
        configuration.GuestRemoteTells = new();
        configuration.GuestRemoteShared = null;
        configuration.GuestRemoteUseShared = true;
        RefreshGuestRemotes();
        guestRemotes = new(configuration, guestRemoteProfiles, framework, player, SaveGuestRemotes, Print);
        bid = new FcBid(lifecycle, () => configuration.HousingEnabled && configuration.AutoBid);
        housing = new HousingShortcut(framework, gui, client, data, log, lifecycle, player, conditions,
            request => request.TellTriggered ? configuration.RoomMatesEnabled : configuration.HousingEnabled, Print);
        roomMatesEntries = RoomMatesRule.LoadEntries(configuration.RoomMatesRules,
            configuration.RoomMatesPattern, configuration.RoomMatesProperty);
        configuration.RoomMatesRules = roomMatesEntries;
        configuration.RoomMatesPattern = "";
        configuration.RoomMatesProperty = 0;
        RefreshRoomMatesRules();

        if (!commands.AddHandler(Command, new CommandInfo(OnCommand) { HelpMessage = "Open XIVKit.", ShowInHelp = true }))
        {
            bid.Dispose();
        housing.Dispose();
            throw new InvalidOperationException("The /xivkit command is already registered.");
        }

        configuration.BedRoutes ??= new();
        privateRoom = new PrivateRoomShortcut(pluginInterface, framework, client, player, conditions, gui, objects, targets, commands, log,
            housing.CurrentProperty, () => configuration.HousingEnabled, configuration.BedRoutes, SaveSettings, Print);
        roomCommandRegistered = commands.AddHandler("/jm", new CommandInfo(OnRoomCommand) { HelpMessage = "Travel to your FC private chambers: /jm room. Go to bed: /jm bed. Cancel: /jm room stop.", ShowInHelp = true });
        if (!roomCommandRegistered) log.Warning("/jm already registered; use /xivkit room instead.");
        configuration.Friends ??= new FriendListSettings();
        friends = new FriendListWindow(configuration.Friends, pluginInterface, framework, client, player, objects, conditions, data, log, SaveSettings, Print);
        friendCommandRegistered = commands.AddHandler("/jfl", new CommandInfo((_, _) => friends.Toggle()) { HelpMessage = "Open or close Jam's Friend List.", ShowInHelp = false });
        if (!friendCommandRegistered) log.Warning("/jfl already registered; use Open in XIVKit Features instead.");
        configuration.ZoneQuantity ??= new ZoneQuantitySettings();
        zoneQuantity = new ZoneQuantityWindow(configuration.ZoneQuantity, framework, gameConfig, client, player, conditions, data, log, SaveSettings);
        poseCommandRegistered = commands.AddHandler("/jampose", new CommandInfo((_, _) => OpenPose()) { HelpMessage = "Open Livepose toggles when enabled.", ShowInHelp = false });
        pluginInterface.ActivePluginsChanged += OnOverlayPluginsChanged;
        RegisterOverlayCommand();
        chat.ChatMessage += OnRoomMatesTell;
        try{hairWindow=createHairWindow();}catch(Exception e){log.Warning("Hair correction initialization failed ({Type}).",e.GetType().Name);}
        pluginInterface.UiBuilder.Draw += Draw;
        pluginInterface.UiBuilder.OpenMainUi += OpenKit;
        pluginInterface.UiBuilder.OpenConfigUi += OpenKit;
    }

    private void OnRoomCommand(string _, string input)
    {
        var route = RoomRoute.Parse(input);
        if (route == RoomCommand.Unknown) { Print("Use /jm room, /jm bed, or /jm room stop."); return; }
        privateRoom.Queue(route);
    }

    private void OnCommand(string _, string input)
    {
        if (CommandReference.IsHelpRequest(input))
        {
            Print("Commands");
            foreach (var line in CommandReference.ChatLines())
                chat.Print(line);
            return;
        }

        Run(Routes.Parse(input));
    }

    private void Run(Request request)
    {
        if (!Routes.CanRun(request.Route, configuration.HousingEnabled))
        {
            Print(HousingDisabled);
            return;
        }

        switch (request.Route)
        {
            case Route.Panel: kitOpen = !kitOpen; break;
            case Route.ZoneQuantityPanel: zoneQuantity.Toggle(); break;
            case Route.OverlayPanel: OpenOverlay(); break;
            case Route.SeamPanel: OpenSeam(); break;
            case Route.HairPanel: OpenHair(); break;
            case Route.HousingPanel: TogglePanel(); break;
            case Route.PrivateRoom: privateRoom.Queue(RoomCommand.Enter); break;
            case Route.PrivateRoomStop: privateRoom.Queue(RoomCommand.Stop); break;
            case Route.PrivateBed: privateRoom.Queue(RoomCommand.Bed); break;
            case Route.GuestPanel: guestRemotes.ToggleOverview(); break;
            case Route.NamedGuestPanel: guestRemotes.OpenNamed(request.GuestRemoteName!); break;
            case Route.Help: Print(CommandReference.UnknownCommand); break;
            default: housing.Queue(request); break;
        }
    }

    private void OnRoomMatesTell(IHandleableChatMessage message)
    {
        if (message.LogKind == XivChatType.TellOutgoing)
        {
            if (!configuration.RoomMatesQuietSharedTriggers) return;
            var receivingRules = configuration.RoomMatesEnabled ? activeRoomMatesRules : [];
            var remotes = configuration.GuestRemoteEnabled ? activeSharedGuestTells : [];
            if (RoomMatesRule.ShouldQuietOutgoingForRemotes(true, receivingRules, remotes, message.OriginalMessage.ExtractText()))
                message.PreventOriginal();
            return;
        }

        if (!configuration.RoomMatesEnabled || message.LogKind != XivChatType.TellIncoming)
            return;

        if (RoomMatesRule.FirstMatch(activeRoomMatesRules, true, message.OriginalMessage.ExtractText(),
            configuration.RoomMatesQuietSharedTriggers) is not { } match) return;

        housing.Queue(match.Request);
        if (match.HideOriginal) message.PreventOriginal();
    }

    private void RefreshGuestRemotes() => activeSharedGuestTells = GuestRemoteProfiles.SharedTells(guestRemoteProfiles);

    private bool SaveGuestRemotes()
    {
        RefreshGuestRemotes();
        return SaveSettings();
    }

    private bool SaveSettings()
    {
        try
        {
            pluginInterface.SavePluginConfig(configuration);
            return true;
        }
        catch (Exception ex)
        {
            log.Warning(ex, "Couldn't save the XIVKit feature setting.");
            Print("The change applies for this session, but couldn't be saved.");
            return false;
        }
    }

    private void RefreshRoomMatesRules() => activeRoomMatesRules = RoomMatesRule.CompileEnabled(roomMatesEntries);

    private void SaveRoomMatesRules()
    {
        RefreshRoomMatesRules();
        roomMatesStatus = SaveSettings() ? "" : "Applied for this session only.";
    }

    private void ResetRoomMatesEditor()
    {
        roomMatesEditIndex = -1;
        roomMatesPattern = "";
        roomMatesProperty = 0;
        roomMatesShared = true;
        roomMatesStatus = "";
    }

    private void OpenRoomMates()
    {
        if (!roomMatesOpen)
            ResetRoomMatesEditor();
        roomMatesOpen = true;
    }

    private void DrawRoomMates()
    {
        if (!roomMatesOpen) return;

        var scale = Math.Max(0.75f, ImGui.GetFontSize() / 14f);
        ImGui.SetNextWindowSize(new Vector2(665, 370) * scale, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new Vector2(490, 250) * scale, new Vector2(float.MaxValue, float.MaxValue));
        if (ImGui.Begin("Room mates###XIVKitRoomMatesRules", ref roomMatesOpen))
        {
            ImGui.TextWrapped("Only incoming tells run rules. If more than one enabled rule matches, only the first one runs.");
            ImGui.TextWrapped("Anyone whose tell matches can trigger a rule. Share your trigger only with people you trust.");
            var quiet = configuration.RoomMatesQuietSharedTriggers;
            if (ImGui.Checkbox("Quiet shared-trigger tells (preview)", ref quiet))
            {
                configuration.RoomMatesQuietSharedTriggers = quiet;
                SaveSettings();
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Hides exact shared triggers you receive or send from game chat. Also checks the Guest Remote's shared word. Other plugins can still show tells.");
            if (!configuration.RoomMatesEnabled)
                ImGui.TextDisabled("Off. Enable Room mates in /xivkit when ready.");
            ImGui.Spacing();

            if (roomMatesEntries.Count == 0)
                ImGui.TextDisabled("No rules yet. Add one below.");
            else
                DrawRoomMatesTable(scale);

            ImGui.Spacing();
            ImGui.TextUnformatted(roomMatesEditIndex >= 0 ? $"Edit rule {roomMatesEditIndex + 1}" : "New rule");
            ImGui.Checkbox("Shared trigger (access + brightness)", ref roomMatesShared);
            ImGui.InputText(roomMatesShared ? "Trigger word###RoomMatesPattern" : "Trigger (regex)###RoomMatesPattern",
                ref roomMatesPattern, RoomMatesRule.MaxPatternLength + 1);
            if (roomMatesShared)
            {
                ImGui.TextWrapped(TriggerFamily.WordHint);
                if (TriggerFamily.IsWord(roomMatesPattern))
                    ImGui.TextWrapped($"{roomMatesPattern} toggles access; {roomMatesPattern}0 to {roomMatesPattern}5 set brightness while you're inside this property.");
            }
            else ImGui.TextDisabled("Use ^ and $ for an exact match.");
            ImGui.Combo("Property", ref roomMatesProperty, "FC private room\0FC house\0Private house\0Apartment\0");
            var editing = roomMatesEditIndex >= 0;
            var atLimit = !editing && roomMatesEntries.Count >= RoomMatesRule.MaxRules;
            ImGui.BeginDisabled(atLimit);
            if (ImGui.Button(editing ? "Save changes" : "Add rule"))
            {
                if (RoomMatesRule.Create(roomMatesPattern, (Property)roomMatesProperty, roomMatesShared) is null)
                    roomMatesStatus = roomMatesShared ? TriggerFamily.WordHint : "Enter a valid, non-empty regex. No rules were changed.";
                else
                {
                    if (editing)
                        roomMatesEntries[roomMatesEditIndex] = roomMatesEntries[roomMatesEditIndex] with
                            { Pattern = roomMatesPattern, Property = roomMatesProperty, SharedTrigger = roomMatesShared };
                    else
                        roomMatesEntries.Add(new() { Pattern = roomMatesPattern, Property = roomMatesProperty, SharedTrigger = roomMatesShared });
                    ResetRoomMatesEditor();
                    SaveRoomMatesRules();
                }
            }
            ImGui.EndDisabled();
            if (editing)
            {
                ImGui.SameLine();
                if (ImGui.Button("Cancel")) ResetRoomMatesEditor();
            }
            if (atLimit)
                ImGui.TextDisabled($"Maximum of {RoomMatesRule.MaxRules} rules.");
            if (!string.IsNullOrEmpty(roomMatesStatus))
                ImGui.TextWrapped(roomMatesStatus);

            if (ImGui.BeginPopupModal("Delete rule?###XIVKitRoomMatesDelete", ImGuiWindowFlags.AlwaysAutoResize))
            {
                ImGui.TextUnformatted("Remove this saved Room mates rule?");
                if (ImGui.Button("Delete"))
                {
                    var removed = roomMatesDeleteIndex;
                    if (removed >= 0 && removed < roomMatesEntries.Count)
                    {
                        roomMatesEntries.RemoveAt(removed);
                        if (roomMatesEditIndex == removed) ResetRoomMatesEditor();
                        else if (roomMatesEditIndex > removed) roomMatesEditIndex--;
                        SaveRoomMatesRules();
                    }
                    roomMatesDeleteIndex = -1;
                    ImGui.CloseCurrentPopup();
                }
                ImGui.SameLine();
                if (ImGui.Button("Cancel"))
                {
                    roomMatesDeleteIndex = -1;
                    ImGui.CloseCurrentPopup();
                }
                ImGui.EndPopup();
            }
        }
        ImGui.End();
    }

    private void DrawRoomMatesTable(float scale)
    {
        var height = ImGui.GetFrameHeightWithSpacing() * (Math.Min(roomMatesEntries.Count, 5) + 1) + 4 * scale;
        if (!ImGui.BeginTable("###RoomMatesRules", 4,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY,
            new Vector2(0, height))) return;

        ImGui.TableSetupColumn("On", ImGuiTableColumnFlags.WidthFixed, 32 * scale);
        ImGui.TableSetupColumn("Trigger", ImGuiTableColumnFlags.WidthStretch, 1f);
        ImGui.TableSetupColumn("Command", ImGuiTableColumnFlags.WidthStretch, 1.15f);
        ImGui.TableSetupColumn("Actions", ImGuiTableColumnFlags.WidthFixed, 106 * scale);
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableHeadersRow();
        var deleteIndex = -1;

        for (var index = 0; index < roomMatesEntries.Count; index++)
        {
            var entry = roomMatesEntries[index];
            ImGui.PushID(index);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            var enabled = entry.Enabled;
            if (ImGui.Checkbox("##Enabled", ref enabled))
            {
                roomMatesEntries[index] = entry with { Enabled = enabled };
                SaveRoomMatesRules();
            }
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(entry.Pattern);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(entry.Pattern);
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(entry.SharedTrigger
                ? $"{Routes.PropertyName((Property)entry.Property)}: access + lights"
                : RoomMatesRule.Command((Property)entry.Property));
            ImGui.TableNextColumn();
            if (ImGui.SmallButton("Edit"))
            {
                roomMatesEditIndex = index;
                roomMatesPattern = entry.Pattern;
                roomMatesProperty = entry.Property;
                roomMatesShared = entry.SharedTrigger;
                roomMatesStatus = "";
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("Delete")) deleteIndex = index;
            ImGui.PopID();
        }
        ImGui.EndTable();

        if (deleteIndex >= 0)
        {
            roomMatesDeleteIndex = deleteIndex;
            ImGui.OpenPopup("Delete rule?###XIVKitRoomMatesDelete");
        }
    }

    private void Print(string message) => chat.Print($"[{KitName}] {message}");

    private void OpenKit() => kitOpen = true;

    private void DrawKit()
    {
        if (!kitOpen) return;

        var scale = Math.Max(0.75f, ImGui.GetFontSize() / 14f);
        ImGui.SetNextWindowSize(new Vector2(510, 290) * scale, ImGuiCond.FirstUseEver);
        ImGui.SetNextWindowSizeConstraints(new Vector2(330, 165) * scale,
            new Vector2(float.MaxValue, float.MaxValue));

        // New ID gives existing installs the larger default instead of restoring the tiny old window.
        if (ImGui.Begin(KitName + "###XIVKitFeatureBrowser", ref kitOpen))
        {
            if (ImGui.BeginTabBar("###XIVKitTabs"))
            {
                if (ImGui.BeginTabItem("Features"))
                {
                    DrawFeatures();
                    ImGui.EndTabItem();
                }
                if (ImGui.BeginTabItem("Commands List"))
                {
                    DrawCommandsList();
                    ImGui.EndTabItem();
                }
                ImGui.EndTabBar();
            }
        }
        ImGui.End();
    }

    private void OpenPose()
    {
        if (!configuration.PoseToolEnabled) { Print("Enable Livepose toggles in /xivkit first."); return; }
        try { (poseWindow ??= createPoseWindow()).Show(); } catch (Exception ex) { log.Warning(ex, "Pose Tool unavailable."); Print("Could not open Pose Tool."); }
    }

    private void OnOverlayPluginsChanged(IActivePluginsChangedEventArgs args) =>
        Interlocked.Exchange(ref overlayPluginStateDirty, 1);

    private bool StandaloneOverlayLoaded(bool force = false)
    {
        if (Interlocked.Exchange(ref overlayPluginStateDirty, 0) != 0 || force)
            standaloneOverlayLoaded = pluginInterface.InstalledPlugins.Any(p =>
                p.IsLoaded && string.Equals(p.InternalName, "JamsOverlayTool", StringComparison.OrdinalIgnoreCase));
        return standaloneOverlayLoaded;
    }


    private void RegisterOverlayCommand()
    {
        if (!configuration.OverlayToolEnabled) return;
        if (StandaloneOverlayLoaded()) { UnregisterOverlayCommand(); return; }
        if (commands.Commands.TryGetValue(OverlayCommand, out var current))
        {
            if (!ReferenceEquals(current, overlayCommand)) overlayCommand = null;
            return;
        }
        var info = new CommandInfo((_, _) => OpenOverlay()) { HelpMessage = "Open or close XIVKit's Overlay Tool.", ShowInHelp = false };
        overlayCommand = commands.AddHandler(OverlayCommand, info) ? info : null;
    }

    private void UnregisterOverlayCommand()
    {
        if (overlayCommand is not null && commands.Commands.TryGetValue(OverlayCommand, out var current)
            && ReferenceEquals(current, overlayCommand)) commands.RemoveHandler(OverlayCommand);
        overlayCommand = null;
    }

    private void OpenHair()
    {
        try { (hairWindow ??= createHairWindow()).Toggle(); }
        catch (Exception ex) { log.Warning("Hair Collision unavailable ({Type}).", ex.GetType().Name); Print("Could not open Hair Collision."); }
    }

    private void OpenSeam()
    {
        if (!configuration.SeamFixEnabled) { Print("Enable Seam Fix (experimental) in /xivkit first."); return; }
        try { (seamWindow ??= createSeamWindow()).Toggle(); }
        catch (Exception ex) { log.Warning("Seam Fix unavailable ({Type}).", ex.GetType().Name); Print("Could not open Seam Fix."); }
    }

    private void OpenOverlay()
    {
        if (!configuration.OverlayToolEnabled) { Print("Enable Overlay Tool in /xivkit first."); return; }
        if (StandaloneOverlayLoaded(force: true)) { UnregisterOverlayCommand(); Print("Disable the standalone Jam's Overlay Tool before using the XIVKit version."); return; }
        try { RegisterOverlayCommand(); (overlayWindow ??= createOverlayWindow()).Toggle(); }
        catch (Exception ex) { log.Warning(ex, "Overlay Tool unavailable."); Print("Could not open Overlay Tool."); }
    }

    private void SetOverlayEnabled(bool enable)
    {
        if (!enable && overlayWindow is not null)
        {
            if (!overlayWindow.TryClose()) { Print("Wait until the overlay job finishes and clear any preview before disabling."); return; }
            overlayWindow.Dispose();
            overlayWindow = null;
        }
        configuration.OverlayToolEnabled = enable;
        if (enable) { StandaloneOverlayLoaded(force: true); RegisterOverlayCommand(); } else UnregisterOverlayCommand();
        SaveSettings();
    }

    private void DrawFeatures()
    {
        ImGui.Spacing();

        var housingEnabled = configuration.HousingEnabled;
        if (ImGui.Checkbox("Housing", ref housingEnabled))
        {
            configuration.HousingEnabled = housingEnabled;
            if (!housingEnabled) panelOpen = false;
            SaveSettings();
        }
        DrawFeatureDescription("Guest access and interior brightness shortcuts. (/xivkit housing)");
        ImGui.BeginDisabled(!housingEnabled);
        if (ImGui.Button("Go to my private room")) privateRoom.Queue(RoomCommand.Enter);
        ImGui.SameLine();
        if (ImGui.Button("Stop room travel")) privateRoom.Queue(RoomCommand.Stop);
        ImGui.EndDisabled();
        DrawFeatureDescription("/jm room (experimental; requires Lifestream for estate travel and MappingTheRealm or a saved path for the door).");
        if (housingEnabled && ImGui.CollapsingHeader("Private room bed route")) privateRoom.DrawBedRoute();
        var auto = configuration.AutoBid;
        if (ImGui.Checkbox("Auto-confirm FC lottery deposits (spends gil)", ref auto))
        {
            configuration.AutoBid = auto;
            SaveSettings();
        }
        DrawFeatureDescription("English FC entries including mixed wards. Any price. Entries are final.");
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        var roomMatesEnabled = configuration.RoomMatesEnabled;
        if (ImGui.Checkbox("Room mates", ref roomMatesEnabled))
        {
            if (roomMatesEnabled && activeRoomMatesRules.Length == 0)
            {
                OpenRoomMates();
                roomMatesStatus = "Add or check at least one rule, then enable Room mates.";
            }
            else
            {
                configuration.RoomMatesEnabled = roomMatesEnabled;
                SaveSettings();
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("Configure##RoomMates")) OpenRoomMates();
        DrawFeatureDescription("Let others adjust your housing settings");
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();

        var guestRemoteEnabled = configuration.GuestRemoteEnabled;
        if (ImGui.Checkbox("Guest Remote", ref guestRemoteEnabled))
        {
            configuration.GuestRemoteEnabled = guestRemoteEnabled;
            if (!guestRemoteEnabled) guestRemotes.Hide();
            SaveSettings();
        }
        ImGui.SameLine();
        ImGui.BeginDisabled(!configuration.GuestRemoteEnabled);
        if (ImGui.Button("Open##GuestRemote")) guestRemotes.ToggleOverview();
        ImGui.EndDisabled();
        DrawFeatureDescription("Housing remotes for adjusting other people's housing settings (/xivkit guest).");
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        var friendEnabled = configuration.Friends.Enabled;
        if (ImGui.Checkbox("Friend List", ref friendEnabled))
        {
            configuration.Friends.Enabled = friendEnabled;
            if (!friendEnabled) friends.Hide();
            SaveSettings();
        }
        ImGui.SameLine();
        ImGui.BeginDisabled(!configuration.Friends.Enabled);
        if (ImGui.Button("Open##FriendList")) friends.Toggle();
        ImGui.EndDisabled();
        DrawFeatureDescription("A searchable friend list with configurable background refresh (/jfl).");
        if (configuration.Friends.Enabled && !friendCommandRegistered)
            ImGui.TextWrapped("/jfl is in use by another plugin; use the Open button.");
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        bool quantityEnabled = configuration.ZoneQuantity.Enabled;
        if (ImGui.Checkbox("Zone Quantity", ref quantityEnabled)) zoneQuantity.SetEnabled(quantityEnabled);
        ImGui.SameLine();
        if (ImGui.Button("Configure##ZoneQuantity")) zoneQuantity.Show();
        DrawFeatureDescription("Set Character and Object Quantity automatically per zone (/xivkit quantity).");
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        bool poseEnabled = configuration.PoseToolEnabled;
        ImGui.BeginDisabled(poseWindow?.Busy == true);
        if (ImGui.Checkbox("Livepose toggles", ref poseEnabled))
        {
            configuration.PoseToolEnabled = poseEnabled;
            if (!poseEnabled) { poseWindow?.Dispose(); poseWindow = null; }
            SaveSettings();
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(!configuration.PoseToolEnabled);
        if (ImGui.Button("Open##LivePoseToMod")) OpenPose();
        ImGui.EndDisabled();
        DrawFeatureDescription("Bake saved LivePose offsets into a selected animation, export a local PMP or add a toggle to the original mod (/jampose).");
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        bool overlayEnabled = configuration.OverlayToolEnabled;
        ImGui.BeginDisabled(overlayWindow?.Busy == true);
        if (ImGui.Checkbox("Overlay Tool", ref overlayEnabled)) SetOverlayEnabled(overlayEnabled);
        ImGui.EndDisabled();
        bool standaloneLoaded = configuration.OverlayToolEnabled && standaloneOverlayLoaded;
        ImGui.SameLine();
        ImGui.BeginDisabled(!configuration.OverlayToolEnabled || standaloneLoaded);
        if (ImGui.Button("Open##OverlayTool")) OpenOverlay();
        ImGui.EndDisabled();
        DrawFeatureDescription("Layer and edit body tattoo PNGs, preview on your character, and export a local PMP. Requires Penumbra. (/jamoverlay or /xivkit overlay)");
        if (standaloneLoaded) ImGui.TextWrapped("Disable the standalone Jam's Overlay Tool to use this version.");
        else if (configuration.OverlayToolEnabled && overlayCommand is null)
            ImGui.TextWrapped("/jamoverlay is already in use; open here or use /xivkit overlay.");
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
        bool seamEnabled = configuration.SeamFixEnabled;
        ImGui.BeginDisabled(seamWindow?.Busy == true);
        if (ImGui.Checkbox("Seam Fix (experimental)", ref seamEnabled))
        {
            if (seamEnabled || seamWindow is null || seamWindow.TryClose())
            {
                configuration.SeamFixEnabled = seamEnabled;
                if (!seamEnabled) { seamWindow?.Dispose(); seamWindow = null; }
                SaveSettings();
            }
        }
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(!configuration.SeamFixEnabled);
        if (ImGui.Button("Open##SeamFix")) OpenSeam();
        ImGui.EndDisabled();
        DrawFeatureDescription("Match face and body neck textures, preview and save a local PMP. Works best on modded body + sculpt. Requires Penumbra. (/xivkit seam)");
        ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
        if(hairWindow is not null)hairWindow.DrawLiveToggle("Live hair correction",enableSyncWhenStarting:true);
        else ImGui.TextDisabled("Live hair correction unavailable.");
        ImGui.SameLine();
        if (ImGui.Button("Configure##HairCollision")) OpenHair();
        DrawFeatureDescription("Automatically correct compatible back hair. Keeps running when the window closes. (/xivkit hair)");
        ImGui.Spacing(); ImGui.Separator(); ImGui.Spacing();
        bool testingEnabled=configuration.JamieTestingEnabled;
        ImGui.BeginDisabled(hairWindow?.Busy==true);
        if(ImGui.Checkbox("Jamie Testing (experimental)",ref testingEnabled)){
            configuration.JamieTestingEnabled=testingEnabled;
            if(!testingEnabled)hairWindow?.CloseTesting();
            SaveSettings();
        }
        ImGui.EndDisabled();ImGui.SameLine();
        ImGui.BeginDisabled(!configuration.JamieTestingEnabled||hairWindow is null);
        if(ImGui.Button("Open##JamieTesting"))hairWindow?.ToggleTesting();
        ImGui.EndDisabled();
        DrawFeatureDescription("Optional local-only hair transform diagnostics. Captures selected bone transforms for testing; requires Penumbra.");
    }

    private static void DrawFeatureDescription(string description)
    {
        var indent = ImGui.GetFrameHeightWithSpacing();
        ImGui.Indent(indent);
        ImGui.PushTextWrapPos(0);
        ImGui.TextDisabled(description);
        ImGui.PopTextWrapPos();
        ImGui.Unindent(indent);
    }

    private static void DrawCommandsList()
    {
        ImGui.Spacing();
        foreach (var section in CommandReference.Sections)
        {
            DrawCommandSection(section.Name);
            foreach (var entry in section.Entries)
                DrawCommand(entry.Command, entry.Description);
            if (section.Note is not null)
                ImGui.TextWrapped(section.Note);
        }
    }

    private static void DrawCommandSection(string heading)
    {
        ImGui.Spacing();
        ImGui.TextUnformatted(heading);
        ImGui.Separator();
    }

    private static void DrawCommand(string command, string description)
    {
        ImGui.TextWrapped(command);
        ImGui.Indent();
        ImGui.TextWrapped(description);
        ImGui.Unindent();
        ImGui.Spacing();
    }

    private void TogglePanel()
    {
        panelOpen = !panelOpen;
        pickPropertyOnOpen = panelOpen;
    }

    private void Draw()
    {
        // Refresh command ownership only on plugin-list changes, not every frame.
        if (configuration.OverlayToolEnabled && Volatile.Read(ref overlayPluginStateDirty) != 0)
        {
            if (StandaloneOverlayLoaded()) UnregisterOverlayCommand(); else RegisterOverlayCommand();
        }
        DrawKit();
        DrawRoomMates();
        guestRemotes.Draw();
        friends.Draw();
        zoneQuantity.Draw();
        if (configuration.PoseToolEnabled) poseWindow?.Draw();
        if (configuration.SeamFixEnabled) seamWindow?.Draw();
        hairWindow?.Draw();
        if(configuration.JamieTestingEnabled)hairWindow?.DrawTesting();
        if (configuration.OverlayToolEnabled && overlayWindow is not null)
        {
            if (standaloneOverlayLoaded)
            {
                // Stop this instance and clear only its own temporary preview.
                overlayWindow.Dispose();
                overlayWindow = null;
                Print("Overlay Tool closed because the standalone plugin was enabled.");
            }
            else overlayWindow.Draw();
        }
        if (!panelOpen || !configuration.HousingEnabled) return;

        if (pickPropertyOnOpen)
        {
            pickPropertyOnOpen = false;
            var property = housing.CurrentProperty();
            selected = property.HasValue ? (int)property.Value + 1 : 0;
        }

        if (ImGui.Begin("Housing Remote###JTweaksMain", ref panelOpen, ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextUnformatted("Brightness");
            for (var level = Routes.FirstBrightnessLevel; level <= Routes.LastBrightnessLevel; ++level)
            {
                ImGui.SameLine();
                if (ImGui.Button($"{level}##Brightness")) Run(new(Route.Brightness, BrightnessLevel: level));
                if (ImGui.IsItemHovered()) ImGui.SetTooltip($"Set current room brightness to {level}");
            }
            ImGui.Separator();
            ImGui.Combo("Property", ref selected, "Select a property\0FC private room\0FC house\0Private house\0Apartment\0");
            ImGui.BeginDisabled(selected == 0);
            if (ImGui.Button("Lock guests out")) Run(new(Route.Access, (Property)(selected - 1), Intent.Lock));
            ImGui.SameLine();
            if (ImGui.Button("Allow guests")) Run(new(Route.Access, (Property)(selected - 1), Intent.Unlock));
            ImGui.EndDisabled();
        }
        ImGui.End();
    }

    public void Dispose()
    {
        pluginInterface.ActivePluginsChanged -= OnOverlayPluginsChanged;
        pluginInterface.UiBuilder.OpenConfigUi -= OpenKit;
        pluginInterface.UiBuilder.OpenMainUi -= OpenKit;
        pluginInterface.UiBuilder.Draw -= Draw;
        chat.ChatMessage -= OnRoomMatesTell;
        commands.RemoveHandler(Command);
        if (roomCommandRegistered) commands.RemoveHandler("/jm");
        privateRoom.Dispose();
        if (friendCommandRegistered) commands.RemoveHandler("/jfl");
        if (poseCommandRegistered) commands.RemoveHandler("/jampose");
        UnregisterOverlayCommand();
        overlayWindow?.Dispose();
        seamWindow?.Dispose();
        hairWindow?.Dispose();
        poseWindow?.Dispose();
        zoneQuantity.Dispose();
        friends.Dispose();
        guestRemotes.Dispose();
        bid.Dispose();
        housing.Dispose();
    }
}

public sealed class KitConfiguration : IPluginConfiguration
{
    public int Version { get; set; }
    public bool AutoBid { get; set; }
    public bool HousingEnabled { get; set; } = true;
    public Dictionary<ulong, SavedBedRoute> BedRoutes { get; set; } = new();
    public FriendListSettings Friends { get; set; } = new();
    public ZoneQuantitySettings ZoneQuantity { get; set; } = new();
    public bool PoseToolEnabled { get; set; } = false;
    public bool OverlayToolEnabled { get; set; } = false;
    public bool SeamFixEnabled { get; set; } = false;
    public bool HairCollisionEnabled { get; set; } = false;
    public bool JamieTestingEnabled { get; set; } = false;
    public string PoseImportFolder { get; set; } = "";
    public string PoseExportFolder { get; set; } = "";
    public bool GuestRemoteEnabled { get; set; }
    public List<GuestRemoteProfile>? GuestRemotes { get; set; }
    // Read the single-remote settings only when no multi-remote list has been saved.
    public Dictionary<GuestButton, GuestTell> GuestRemoteTells { get; set; } = new();
    public bool GuestRemoteUseShared { get; set; } = true;
    public GuestTell? GuestRemoteShared { get; set; }
    public bool RoomMatesEnabled { get; set; }
    public bool RoomMatesQuietSharedTriggers { get; set; } = true;
    public List<RoomMatesEntry>? RoomMatesRules { get; set; }
    // Read the single-rule preview's configuration on first load after updating.
    public string RoomMatesPattern { get; set; } = "";
    public int RoomMatesProperty { get; set; }
}
