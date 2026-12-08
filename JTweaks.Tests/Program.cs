using JTweaks.Housing;

int checks = 0;
void Check<T>(T actual, T expected)
{
    checks++;
    if (!EqualityComparer<T>.Default.Equals(actual, expected))
        throw new Exception($"Check {checks}: expected {expected}, got {actual}");
}

Check(Routes.Parse(""), new Request(Route.Panel));
Check(Routes.Parse(" Lights "), new Request(Route.Help));
Check(Routes.Parse("housing"), new Request(Route.HousingPanel));
Check(Routes.Parse("housing brightness"), new Request(Route.Brightness));
Check(Routes.Parse("housing brightness 9"), new Request(Route.Help));
Check(Routes.Parse("housing chamber"), new Request(Route.Access, Property.Chamber, Intent.Toggle));
Check(Routes.Parse("  HOUSING fc   LOCK"), new Request(Route.Access, Property.Fc, Intent.Lock));
Check(Routes.Parse("housing private unlock"), new Request(Route.Access, Property.Private, Intent.Unlock));
Check(Routes.Parse("housing apt toggle"), new Request(Route.Access, Property.Apartment, Intent.Toggle));
Check(Routes.Parse("housing apt settings"), new Request(Route.Help));
Check(Routes.Parse("unlock"), new Request(Route.Help));
Check(Routes.Parse("housing chamber lock unlock"), new Request(Route.Help));

Check(Routes.ChoiceAddon(Step.Housing, true, false, false), "HousingMenu");
Check(Routes.ChoiceAddon(Step.Housing, false, true, false), null);
Check(Routes.ChoiceAddon(Step.Estate, false, true, false), "SelectString");
Check(Routes.ChoiceAddon(Step.Property, true, false, false), "HousingMenu");
Check(Routes.ChoiceAddon(Step.Property, true, true, false), null);
Check(Routes.ChoiceAddon(Step.Property, true, false, true), null);
Check(Routes.ChoiceAddon(Step.AccessDialog, true, false, false), null);
Check(Routes.ChoiceAddon(Step.BrightnessDialog, true, false, false), null);
Check(Routes.IsEstateChoiceWindow(Step.Estate, "HousingSelectHouse"), true);
Check(Routes.IsEstateChoiceWindow(Step.Property, "HousingSelectHouse"), false);
Check(Routes.IsEstateChoiceWindow(Step.Housing, "HousingSelectHouse"), false);
Check(Routes.IsEstateChoiceWindow(Step.Property, "HousingSubmenu"), true);
Check(Routes.IsEstateChoiceWindow(Step.AccessDialog, "HousingSubmenu"), false);
Check(Routes.IsEstateChoiceWindow(Step.Estate, "Inventory"), false);
Check(Routes.Parse("brightness"), new Request(Route.Help));
Check(Routes.Parse("chamber"), new Request(Route.Help));
Check(Routes.Parse("housing chamber unlock"), new Request(Route.Access, Property.Chamber, Intent.Unlock));
Check(Routes.Parse("housing other"), new Request(Route.Help));
Check(Routes.CanRun(Route.Panel, false), true);
Check(Routes.CanRun(Route.HousingPanel, false), false);
Check(Routes.CanRun(Route.Brightness, false), false);
Check(Routes.CanRun(Route.Access, false), false);
Check(Routes.CanRun(Route.HousingPanel, true), true);
Check(Routes.CanRun(Route.Access, true), true);
Request light = new(Route.Brightness);
Request room = new(Route.Access, Property.Chamber, Intent.Toggle);
Request fc = new(Route.Access, Property.Fc, Intent.Lock);
Request house = new(Route.Access, Property.Private, Intent.Unlock);
Request apt = new(Route.Access, Property.Apartment, Intent.Lock);
string[] chamberHousing = ["Indoor Furnishings", "Furnishing Color", "Remodel Interior", "Estate Settings", "Preview Indoor Furnishings", "Interior Settings", "Move to Chamber Door"];
Check(Routes.FindChoice(room, Step.Housing, chamberHousing), 3);
Check(Routes.FindChoice(light, Step.Housing, chamberHousing), 5);
Check(Routes.FindChoice(light, Step.Housing, ["Indoor Furnishings", "Interior Settings", "Estate Settings"]), 1);
Check(Routes.FindChoice(light, Step.Housing, ["Estate Settings", "Adjust Lighting"]), 1);
Check(Routes.FindChoice(light, Step.Housing, ["Interior Settings", "Exit"]), -1);
Check(Routes.FindChoice(light, Step.Housing, ["Indoor Furnishings", "Adjust Lighting", "Interior Settings"]), -1);
Check(Routes.FindChoice(room, Step.Housing, ["Estate Settings", "Indoor Furnishings"]), 0);
Check(Routes.FindChoice(fc, Step.Housing, ["Estate Settings", "Enter"]), -1);
Check(Routes.FindChoice(room, Step.Estate, ["Free Company Estate", "Private Chambers"]), 1);
Check(Routes.FindChoice(fc, Step.Estate, ["Free Company Estate", "Private Chambers"]), 0);
Check(Routes.FindChoice(house, Step.Estate, ["Apartment", "Private Estate"]), 1);
Check(Routes.FindChoice(apt, Step.Estate, ["Apartment", "Private Estate"]), 0);
Check(Routes.FindChoice(house, Step.Estate, ["Free Company Estate"]), -1);
Check(Routes.FindChoice(room, Step.Property, ["Change Room Name", "Vacate Chambers", "Guest Access Settings"]), 2);
Check(Routes.FindChoice(apt, Step.Property, ["Change Apartment Name", "Guest Access Settings"]), 1);
Check(Routes.FindChoice(fc, Step.Property, ["Rename Estate", "Guest Access Settings"]), 1);
Check(Routes.FindChoice(apt, Step.Property, ["Change Room Name", "Guest Access Settings"]), -1);
Check(Routes.FindChoice(room, Step.Property, ["Vacate Private Chambers", "Guest Access Settings"]), -1);
Check(Routes.FindChoice(room, Step.Property, ["Change Room Name", "Guest Access Settings", "Guest Access Settings"]), -1);
Check(Routes.FindChoice(fc, Step.AccessDialog, ["Rename Estate", "Guest Access Settings"]), -1);
for (uint mask = 0; mask <= 3; mask++)
{
    Check<uint?>(Routes.DesiredMask(mask, Intent.Toggle), mask ^ 1);
    Check<uint?>(Routes.DesiredMask(mask, Intent.Lock), mask & ~1u);
    Check<uint?>(Routes.DesiredMask(mask, Intent.Unlock), mask | 1u);
}
Check<uint?>(Routes.DesiredMask(4, Intent.Unlock), null);
Check<uint?>(Routes.DesiredMask(1, (Intent)99), null);
PropertyLocation hall = new(91, 339, 13, 5, 0);
PropertyLocation chamber = hall with { Room = 7 };
PropertyLocation privateHouse = hall with { Unit = 31 };
PropertyLocation apartment = hall with { Unit = 128, Room = 7 };
(Property Property, PropertyLocation Location)[] owned =
    [(Property.Fc, hall), (Property.Chamber, chamber), (Property.Private, privateHouse), (Property.Apartment, apartment)];
Check<Property?>(Routes.MatchCurrentProperty(hall, 0, owned), Property.Fc);
Check<Property?>(Routes.MatchCurrentProperty(chamber, 0, owned), Property.Chamber);
Check<Property?>(Routes.MatchCurrentProperty(privateHouse, 0, owned), Property.Private);
Check<Property?>(Routes.MatchCurrentProperty(apartment, 0, owned), Property.Apartment);
Check<Property?>(Routes.MatchCurrentProperty(hall with { District = 999 }, hall.District, owned), Property.Fc);
Check<Property?>(Routes.MatchCurrentProperty(hall with { World = 92 }, 0, owned), null);
Check<Property?>(Routes.MatchCurrentProperty(hall with { District = 340 }, 0, owned), null);
Check<Property?>(Routes.MatchCurrentProperty(hall with { Ward = 6 }, 0, owned), null);
Check<Property?>(Routes.MatchCurrentProperty(chamber with { Room = 8 }, 0, owned), null);
Check<Property?>(Routes.MatchCurrentProperty(default, 0, owned), null);
Check<Property?>(Routes.MatchCurrentProperty(hall, 0, [(Property.Fc, hall), (Property.Private, hall)]), null);
Console.WriteLine($"{checks} menu, command and access-preservation checks passed.");
