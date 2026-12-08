using System.Numerics;
using Dalamud.Configuration;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using JTweaks.Housing;

namespace JTweaks;

public sealed class Plugin : IDalamudPlugin
{
    private const string KitName = "Jam's XIVKit";
    private const string Command = "/xivkit";
    private const string HousingDisabled = "Housing is off. Turn it on in /xivkit.";
    private const string Help = "/xivkit | /xivkit housing | /xivkit housing brightness | /xivkit housing <chamber|fc|private|apt> [lock|unlock]";
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly ICommandManager commands;
    private readonly IChatGui chat;
    private readonly HousingShortcut housing;
    private readonly KitConfiguration configuration;
    private readonly IPluginLog log;
    private bool kitOpen;
    private bool panelOpen;
    private int selected;
    private bool pickPropertyOnOpen;

    public Plugin(IDalamudPluginInterface pluginInterface, ICommandManager commands, IChatGui chat,
        IFramework framework, IGameGui gui, IClientState client, IDataManager data, IPluginLog log, IAddonLifecycle lifecycle, IPlayerState player, ICondition conditions)
    {
        this.pluginInterface = pluginInterface;
        this.commands = commands;
        this.chat = chat;
        this.log = log;
        configuration = pluginInterface.GetPluginConfig() as KitConfiguration ?? new();
        housing = new HousingShortcut(framework, gui, client, data, log, lifecycle, player, conditions,
            () => configuration.HousingEnabled, Print);

        if (!commands.AddHandler(Command, new CommandInfo(OnCommand) { HelpMessage = "Open the feature panel. Add housing for the remote or housing brightness for interior lighting. Use housing <chamber|fc|private|apt> [lock|unlock] for guest access." }))
        {
            housing.Dispose();
            throw new InvalidOperationException("The /xivkit command is already registered.");
        }

        pluginInterface.UiBuilder.Draw += Draw;
        pluginInterface.UiBuilder.OpenMainUi += OpenKit;
        pluginInterface.UiBuilder.OpenConfigUi += OpenKit;
    }

    private void OnCommand(string _, string input) => Run(Routes.Parse(input));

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
            case Route.HousingPanel: OpenPanel(); break;
            case Route.Help: Print(Help); break;
            default: housing.Queue(request); break;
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
            ImGui.TextUnformatted("Features");
            ImGui.Separator();
            ImGui.Spacing();

            var housingEnabled = configuration.HousingEnabled;
            if (ImGui.Checkbox("Housing", ref housingEnabled))
            {
                configuration.HousingEnabled = housingEnabled;
                if (!housingEnabled) panelOpen = false;
                try { pluginInterface.SavePluginConfig(configuration); }
                catch (Exception ex)
                {
                    log.Warning(ex, "Couldn't save the XIVKit feature setting.");
                    Print("The change applies for this session, but couldn't be saved.");
                }
            }
            ImGui.Indent(ImGui.GetFrameHeightWithSpacing());
            ImGui.TextDisabled("Guest access and interior brightness shortcuts.");
            ImGui.Unindent(ImGui.GetFrameHeightWithSpacing());
            ImGui.Spacing();
            ImGui.Separator();
        }
        ImGui.End();
    }

    private void OpenPanel()
    {
        if (panelOpen) return;
        pickPropertyOnOpen = true;
        panelOpen = true;
    }

    private void Draw()
    {
        DrawKit();
        if (!panelOpen || !configuration.HousingEnabled) return;

        if (pickPropertyOnOpen)
        {
            pickPropertyOnOpen = false;
            var property = housing.CurrentProperty();
            selected = property.HasValue ? (int)property.Value + 1 : 0;
        }

        if (ImGui.Begin("Housing Remote###JTweaksMain", ref panelOpen, ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextUnformatted("Housing");
            if (ImGui.Button("Brightness")) Run(new(Route.Brightness));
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
        pluginInterface.UiBuilder.OpenConfigUi -= OpenKit;
        pluginInterface.UiBuilder.OpenMainUi -= OpenKit;
        pluginInterface.UiBuilder.Draw -= Draw;
        commands.RemoveHandler(Command);
        housing.Dispose();
    }
}

public sealed class KitConfiguration : IPluginConfiguration
{
    public int Version { get; set; }
    public bool HousingEnabled { get; set; } = true;
}