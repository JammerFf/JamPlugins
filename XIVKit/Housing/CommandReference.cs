namespace JTweaks.Housing;

internal static class CommandReference
{
    internal const string Root = "/xivkit";
    internal const string Help = Root + " help";
    internal const string UnknownCommand = "Unknown command. Use " + Help + " to see the command list.";

    internal sealed record Entry(string Command, string Description);
    internal sealed record Section(string Name, Entry[] Entries, string? Note = null);

    internal static IReadOnlyList<Section> Sections { get; } =
    [
        new("General",
        [
            new(Root, "Open or close the XIVKit window."),
            new(Help, "Print this command list in your chat."),
        ]),
        new("Housing",
        [
            new(Root + " housing", "Open or close the Housing Remote."),
            new("/jm room", "Travel to your own FC private chambers (experimental)."),
            new("/jm room stop", "Cancel private-room or bed travel."),
            new("/jm bed", "Enter your room, follow your saved bed route and doze."),
            new("/jm bed stop", "Cancel bed travel."),
            new(Root + " bed", "Fallback command for /jm bed."),
            new(Root + " room", "Fallback command for /jm room."),
            new(Root + " housing brightness", "Open or close the original Interior Settings menu."),
            new(Root + " housing brightness 0", "Set the room you are in to brightness 0."),
            new(Root + " housing brightness 1", "Set the room you are in to brightness 1."),
            new(Root + " housing brightness 2", "Set the room you are in to brightness 2."),
            new(Root + " housing brightness 3", "Set the room you are in to brightness 3."),
            new(Root + " housing brightness 4", "Set the room you are in to brightness 4."),
            new(Root + " housing brightness 5", "Set the room you are in to brightness 5."),
            new(RoomMatesRule.Command(Property.Chamber), "Toggle guest access to your FC private room."),
            new(RoomMatesRule.Command(Property.Fc), "Toggle guest access to your FC house."),
            new(RoomMatesRule.Command(Property.Private), "Toggle guest access to your private house."),
            new(RoomMatesRule.Command(Property.Apartment), "Toggle guest access to your apartment."),
        ],
        "Add lock or unlock to any guest access command to set it directly (e.g. /xivkit housing chamber lock). Toggle is the default."),
        new("Room mates", [],
            "No separate slash command. Open /xivkit > Features > Room mates > Configure. A regex rule toggles access; a shared trigger also accepts suffixes 0–5 for brightness in the selected property."),
        new("Guest Remote",
        [
            new(Root + " guest", "Open or close the Guest Remotes overview."),
            new(Root + " guest <name>", "Open a named remote without sending a tell. Enter its name without quotes."),
        ],
        "Right-click to set individual triggers, or use one shared trigger with the recipient’s matching Room mates rule."),
        new("Friend List",
        [
            new("/jfl", "Open or close Jam's Friend List after enabling it in XIVKit."),
        ],
        "Choose a 5 or 10 minute refresh interval and whether to refresh when opening in the Friend List settings."),
        new("Zone Quantity",
        [
            new(Root + " quantity", "Configure a default character and object quantity and zone-specific overrides."),
        ]),
        new("Overlay Tool",
        [
            new("/jamoverlay", "Open or close Overlay Tool after enabling it in XIVKit."),
            new(Root + " overlay", "Open or close Overlay Tool, including when /jamoverlay is unavailable."),
        ], "Requires Penumbra. Disable the standalone Jam's Overlay Tool before using the integrated version."),
        new("Hair Collision (prototype)",
        [
            new(Root + " hair", "Open or close Hair Collision after enabling it in XIVKit."),
        ], "Requires Penumbra and compatible simulated hair bones."),
        new("Seam Fix (experimental)",
        [
            new(Root + " seam", "Open or close Seam Fix after enabling it in XIVKit."),
        ], "Requires Penumbra."),
    ];

    internal static bool IsHelpRequest(string input) =>
        string.Equals(input.Trim(), "help", StringComparison.OrdinalIgnoreCase);

    internal static IEnumerable<string> ChatLines()
    {
        foreach (var section in Sections)
        {
            yield return section.Name;
            foreach (var entry in section.Entries)
                yield return $"{entry.Command}: {entry.Description}";
            if (section.Note is not null)
                yield return section.Note;
        }
    }
}
