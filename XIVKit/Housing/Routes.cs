namespace JTweaks.Housing;

internal enum Route { Panel, HousingPanel, Brightness, Access, Help, GuestPanel, NamedGuestPanel, ZoneQuantityPanel, OverlayPanel, SeamPanel, HairPanel, PrivateRoom, PrivateRoomStop, PrivateBed }
internal enum Property { Chamber, Fc, Private, Apartment }
internal enum Intent { Toggle, Lock, Unlock }
internal enum Step { Housing, Estate, Property, AccessDialog, BrightnessDialog }

internal readonly record struct Request(Route Route, Property Property = default, Intent Intent = default, bool TellTriggered = false, int? BrightnessLevel = null, string? GuestRemoteName = null);

internal readonly record struct PropertyLocation(ushort World, ushort District, byte Unit, byte Ward, short Room)
{
    internal bool IsKnown => World != 0 && District != 0;
}

internal static class Routes
{
    internal const int FirstBrightnessLevel = 0;
    internal const int LastBrightnessLevel = 5;

    internal static bool IsBrightnessLevel(int level) => level is >= FirstBrightnessLevel and <= LastBrightnessLevel;

    // The game stores the opposite of the displayed brightness in some contexts.
    // Use the current setting and untouched slider to determine direction, or stop.
    internal static int? BrightnessSliderTarget(int currentLevel, int currentSlider, int requestedLevel) =>
        !IsBrightnessLevel(requestedLevel) || !IsBrightnessLevel(currentLevel) ? null
        : currentSlider == currentLevel ? requestedLevel
        : currentSlider == LastBrightnessLevel - currentLevel ? LastBrightnessLevel - requestedLevel : null;

    internal static Request Parse(string input)
    {
        var words = input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return new(Route.Panel);
        var room = RoomRoute.Parse(input);
        if (room == RoomCommand.Enter) return new(Route.PrivateRoom);
        if (room == RoomCommand.Stop) return new(Route.PrivateRoomStop);
        if (room == RoomCommand.Bed) return new(Route.PrivateBed);
        if (words[0].Equals("hair", StringComparison.OrdinalIgnoreCase))
            return words.Length == 1 ? new(Route.HairPanel) : new(Route.Help);
        if (words[0].Equals("seam", StringComparison.OrdinalIgnoreCase))
            return words.Length == 1 ? new(Route.SeamPanel) : new(Route.Help);
        if (words[0].Equals("overlay", StringComparison.OrdinalIgnoreCase))
            return words.Length == 1 ? new(Route.OverlayPanel) : new(Route.Help);
        if (words[0].Equals("quantity", StringComparison.OrdinalIgnoreCase))
            return words.Length == 1 ? new(Route.ZoneQuantityPanel) : new(Route.Help);
        if (words[0].Equals("guest", StringComparison.OrdinalIgnoreCase))
        {
            if (words.Length == 1) return new(Route.GuestPanel);
            return words.Length == 2 && GuestRemoteProfiles.IsName(words[1])
                ? new(Route.NamedGuestPanel, GuestRemoteName: words[1]) : new(Route.Help);
        }
        words = words.Select(word => word.ToLowerInvariant()).ToArray();
        if (words[0] != "housing") return new(Route.Help);
        if (words.Length == 1) return new(Route.HousingPanel);
        if (words[1] == "brightness")
        {
            if (words.Length == 2) return new(Route.Brightness);
            if (words.Length == 3 && words[2].Length == 1 && IsBrightnessLevel(words[2][0] - '0'))
                return new(Route.Brightness, BrightnessLevel: words[2][0] - '0');
            return new(Route.Help);
        }
        if (words.Length > 3) return new(Route.Help);
        Property? property = words[1] switch
        {
            "chamber" => Property.Chamber, "fc" => Property.Fc,
            "private" => Property.Private, "apt" => Property.Apartment, _ => null
        };
        Intent? intent = words.Length == 2 ? Intent.Toggle : words[2] switch
        {
            "toggle" => Intent.Toggle, "lock" => Intent.Lock,
            "unlock" => Intent.Unlock, _ => null
        };
        return property.HasValue && intent.HasValue ? new(Route.Access, property.Value, intent.Value) : new(Route.Help);
    }

    internal static bool CanRun(Route route, bool housingEnabled) =>
        housingEnabled || route is Route.Panel or Route.Help or Route.GuestPanel or Route.NamedGuestPanel or Route.ZoneQuantityPanel or Route.OverlayPanel or Route.SeamPanel or Route.HairPanel or Route.PrivateRoomStop;

    internal static Property? MatchCurrentProperty(PropertyLocation current, ushort originalDistrict,
        IReadOnlyList<(Property Property, PropertyLocation Location)> owned)
    {
        if (!current.IsKnown) return null;
        Property? result = null;
        foreach (var (property, location) in owned)
        {
            if (!location.IsKnown || current.World != location.World || current.Unit != location.Unit
                || current.Ward != location.Ward || current.Room != location.Room) continue;
            if (location.District != current.District && location.District != originalDistrict) continue;
            if (result != null && result != property) return null;
            result = property;
        }
        return result;
    }

    internal static string PropertyName(Property property) => property switch
    {
        Property.Chamber => "Private Chambers", Property.Fc => "Free Company Estate",
        Property.Private => "Private Estate", Property.Apartment => "Apartment", _ => throw new ArgumentOutOfRangeException(nameof(property))
    };

    internal static string? ChoiceAddon(Step step, bool housing, bool select, bool submenu)
    {
        if (submenu || (step is Step.AccessDialog or Step.BrightnessDialog) || (housing && select)) return null;
        if (housing) return "HousingMenu";
        return select && step != Step.Housing ? "SelectString" : null;
    }

    internal static bool IsEstateChoiceWindow(Step step, string name) =>
        (step == Step.Estate && name == "HousingSelectHouse") ||
        (step == Step.Property && name is "HousingSubmenu" or "HousingSubMenu");

    internal static string StepName(Step step) => step switch
    {
        Step.Housing => "Housing",
        Step.Estate => "Estate Settings",
        Step.Property => "the property menu",
        _ => "Guest Access Settings",
    };

    internal static int FindUnique(IReadOnlyList<string> labels, params string[] choices)
    {
        int found = -1;
        for (int i = 0; i < labels.Count; ++i)
        {
            if (!choices.Contains(labels[i].Trim(), StringComparer.OrdinalIgnoreCase)) continue;
            if (found >= 0) return -1;
            found = i;
        }
        return found;
    }

    internal static int FindChoice(Request request, Step step, IReadOnlyList<string> labels)
    {
        if (step == Step.Housing)
        {
            if (!labels.Any(s => s.Trim() is "Estate Hall" or "Indoor Furnishings" or "Outdoor Furnishings"
                or "Estate Settings" or "Interior Settings"))
                return -1;

            // Require context beyond the label being selected.
            return request.Route == Route.Brightness
                ? labels.Any(s => s.Trim() is "Indoor Furnishings" or "Estate Settings")
                    ? FindUnique(labels, "Interior Settings", "Adjust Lighting") : -1
                : labels.Any(s => s.Trim() is "Estate Hall" or "Indoor Furnishings" or "Outdoor Furnishings" or "Interior Settings")
                    ? FindUnique(labels, "Estate Settings") : -1;
        }
        if (step == Step.Estate) return FindUnique(labels, PropertyName(request.Property));
        if (step != Step.Property) return -1;

        var marker = request.Property switch
        {
            Property.Chamber => FindUnique(labels, "Change Room Name", "Vacate Chambers"),
            Property.Apartment => FindUnique(labels, "Change Apartment Name"),
            _ => FindUnique(labels, "Rename Estate", "Change Estate Name")
        };
        if (request.Property == Property.Chamber && marker < 0 && labels.Any(s => s.Trim() == "Change Room Name")) marker = 0;
        return marker >= 0 ? FindUnique(labels, "Guest Access Settings") : -1;
    }

    internal static uint? DesiredMask(uint current, Intent intent)
    {
        // This preview recognizes the two native options (access and teleport). Never alter other layouts.
        if (current > 3) return null;
        return intent switch
        {
            Intent.Toggle => current ^ 1u,
            Intent.Lock => current & ~1u,
            Intent.Unlock => current | 1u,
            _ => null
        };
    }
}
