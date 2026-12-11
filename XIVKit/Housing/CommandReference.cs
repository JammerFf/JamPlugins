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
            new(Root + " housing brightness", "Open or close Interior Settings. Use Apply to save changes."),
            new(RoomMatesRule.Command(Property.Chamber), "Toggle guest access to your FC private room."),
            new(RoomMatesRule.Command(Property.Fc), "Toggle guest access to your FC house."),
            new(RoomMatesRule.Command(Property.Private), "Toggle guest access to your private house."),
            new(RoomMatesRule.Command(Property.Apartment), "Toggle guest access to your apartment."),
        ],
        "Add lock or unlock to any guest access command to set it directly (e.g. /xivkit housing chamber lock). Toggle is the default."),
        new("Room mates", [],
            "No separate slash command. Open /xivkit > Features > Room mates > Configure. Rules run one of the housing guest access toggles above."),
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
