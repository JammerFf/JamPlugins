namespace JTweaks.Housing;

internal enum RoomCommand { Unknown, Enter, Stop, Bed }

internal static class RoomRoute
{
    internal static RoomCommand Parse(string input) => string.Join(" ", input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant() switch
    {
        "room" => RoomCommand.Enter,
        "room stop" or "bed stop" => RoomCommand.Stop,
        "bed" => RoomCommand.Bed,
        _ => RoomCommand.Unknown,
    };

    // The door is independent evidence when owned-house matching fails or is still loading.
    internal static bool HallAvailable(Property? property, bool chamberDoorAvailable) =>
        property == Property.Fc || chamberDoorAvailable;

    // Only the normal additional-chambers menu is accepted. Never select a numeric slot blindly.
    internal static int FindOwnRoom(IReadOnlyList<string> labels)
    {
        if (Routes.FindUnique(labels, "Move to specified private chambers") < 0 || Routes.FindUnique(labels, "Quit") < 0)
            return -1;
        return Routes.FindUnique(labels, "Move to your private chambers");
    }
}
