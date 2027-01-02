using JTweaks.Housing;
using JTweaks.Friends;

int checks = 0;
void Check<T>(T actual, T expected)
{
    checks++;
    if (!EqualityComparer<T>.Default.Equals(actual, expected))
        throw new Exception($"Check {checks}: expected {expected}, got {actual}");
}

Check(RoomRoute.HallAvailable(Property.Fc, false), true);
Check(RoomRoute.HallAvailable(null, true), true);
Check(RoomRoute.HallAvailable(null, false), false);
Check(RoomRoute.HallAvailable(Property.Private, false), false);
Check(RoomRoute.Parse(" BED "), RoomCommand.Bed);
Check(RoomRoute.Parse("bed stop"), RoomCommand.Stop);
Check(RoomRoute.Parse("bed something"), RoomCommand.Unknown);
Check(Routes.Parse("bed"), new Request(Route.PrivateBed));
Check(Routes.Parse("bed stop"), new Request(Route.PrivateRoomStop));
Check(Routes.CanRun(Route.PrivateBed, false), false);
var bedRoute = new SavedBedRoute { OwnedRoomId = 11, IndoorRoomId = 22, Territory = 33, Points = [new(1, 2, 3), new(4, 5, 6)] };
Check(bedRoute.CanRun(11), true);
Check(bedRoute.CanRun(12), false);
Check(bedRoute.MatchesRoom(11, 22, 33), true);
Check(bedRoute.MatchesRoom(11, 22, 34), false);
Check(bedRoute.MatchesRoom(11, 23, 33), false);
Check(bedRoute.MatchesRoom(12, 22, 33), false);
Check(BedWaypoint.Near(new(4, 5, 6), new(4.5f, 5, 6)), true);
Check(BedWaypoint.Near(new(4, 5, 6), new(4, 7, 6)), false);
Check(new SavedBedRoute().CanRun(0), false);
bedRoute.Points.Add(new(float.NaN, 0, 0));
Check(bedRoute.CanRun(11), false);
Check(RoomRoute.Parse(" room "), RoomCommand.Enter);
Check(RoomRoute.Parse("ROOM   STOP"), RoomCommand.Stop);
Check(RoomRoute.Parse("room workshop"), RoomCommand.Unknown);
Check(RoomRoute.Parse("room 2"), RoomCommand.Unknown);
Check(Routes.Parse("room"), new Request(Route.PrivateRoom));
Check(Routes.Parse("room stop"), new Request(Route.PrivateRoomStop));
Check(Routes.Parse("room extra"), new Request(Route.Help));
Check(Routes.CanRun(Route.PrivateRoom, false), false);
Check(Routes.CanRun(Route.PrivateRoomStop, false), true);
Check(RoomRoute.FindOwnRoom(["Move to the company workshop", "Move to your private chambers", "Move to specified private chambers", "Quit"]), 1);
Check(RoomRoute.FindOwnRoom(["Move to specified private chambers", "Quit", "Move to your private chambers"]), 2);
Check(RoomRoute.FindOwnRoom(["Move to the company workshop", "Move to specified private chambers", "Quit"]), -1);
Check(RoomRoute.FindOwnRoom(["Move to your private chambers", "Quit"]), -1);
Check(RoomRoute.FindOwnRoom(["Move to your private chambers", "Move to your private chambers", "Move to specified private chambers", "Quit"]), -1);
Check(RoomRoute.FindOwnRoom(["Purchase private chambers", "Move to specified private chambers", "Quit"]), -1);
Check(Routes.Parse(""), new Request(Route.Panel));
Check(Routes.Parse("overlay"), new Request(Route.OverlayPanel));
Check(Routes.Parse("hair"), new Request(Route.HairPanel));
Check(Routes.Parse(" HAIR "), new Request(Route.HairPanel));
Check(Routes.Parse("hair invalid"), new Request(Route.Help));
Check(Routes.CanRun(Route.HairPanel, false), true);
Check(CommandReference.Sections.Any(s => s.Name == "Hair Collision (prototype)" && s.Entries.Any(e => e.Command == "/xivkit hair")), true);
Check(Routes.Parse("seam"), new Request(Route.SeamPanel));
Check(Routes.Parse(" SEAM "), new Request(Route.SeamPanel));
Check(Routes.Parse("seam invalid"), new Request(Route.Help));
Check(Routes.CanRun(Route.SeamPanel, false), true);
Check(CommandReference.Sections.Any(s => s.Name == "Seam Fix (experimental)" && s.Entries.Any(e => e.Command == "/xivkit seam")), true);
Check(Routes.Parse(" OVERLAY "), new Request(Route.OverlayPanel));
Check(Routes.Parse("overlay invalid"), new Request(Route.Help));
Check(Routes.CanRun(Route.OverlayPanel, false), true);
Check(CommandReference.Sections.Any(s => s.Name == "Overlay Tool" && s.Entries.Any(e => e.Command == "/jamoverlay")), true);
Check(CommandReference.Sections.Any(s => s.Name == "Overlay Tool" && s.Entries.Any(e => e.Command == "/xivkit overlay")), true);
Check(Routes.Parse(" Lights "), new Request(Route.Help));
Check(Routes.Parse("housing"), new Request(Route.HousingPanel));
Check(Routes.Parse("housing brightness"), new Request(Route.Brightness));
Check(Routes.Parse("housing brightness 9"), new Request(Route.Help));
for (var level = 0; level <= 5; ++level)
{
    Check(Routes.Parse($"  Housing BRIGHTNESS {level}  "), new Request(Route.Brightness, BrightnessLevel: level));
    for (var current = 0; current <= 5; ++current)
    {
        Check(Routes.BrightnessSliderTarget(current, current, level), (int?)level);
        Check(Routes.BrightnessSliderTarget(current, 5 - current, level), (int?)(5 - level));
    }
}
foreach (var bad in new[] { "6", "00", "01", "-1", "+1", "1.5", "2 extra", "５" })
    Check(Routes.Parse("housing brightness " + bad), new Request(Route.Help));
Check(Routes.BrightnessSliderTarget(1, 2, 4), null);
Check(Routes.BrightnessSliderTarget(7, 2, 4), null);
Check(Routes.BrightnessSliderTarget(1, 1, -1), null);
Check(Routes.BrightnessSliderTarget(1, 1, 6), null);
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
var tellExample = RoomMatesRule.Create("^test-trigger$", Property.Chamber)!;
Check<Request?>(tellExample.Match(true, "test-trigger"), new(Route.Access, Property.Chamber, Intent.Toggle, TellTriggered: true));
Check<Request?>(tellExample.Match(false, "test-trigger"), null);
Check<Request?>(tellExample.Match(true, "some test-trigger text"), null);
Check<Request?>(tellExample.Match(true, "test-trigger /logout"), null);
Check<RoomMatesRule?>(RoomMatesRule.Create("[", Property.Chamber), null);
Check<RoomMatesRule?>(RoomMatesRule.Create("", Property.Chamber), null);
Check<RoomMatesRule?>(RoomMatesRule.Create(new string('a', 257), Property.Chamber), null);
Check<RoomMatesRule?>(RoomMatesRule.Create("test-trigger", (Property)99), null);
foreach (var property in Enum.GetValues<Property>())
{
    var toggled = new Request(Route.Access, property, Intent.Toggle, TellTriggered: true);
    Check<Request?>(RoomMatesRule.Create("^test-trigger$", property)!.Match(true, "test-trigger"), toggled);
    Check(Routes.Parse(RoomMatesRule.Command(property)["/xivkit ".Length..]), toggled with { TellTriggered = false });
}
var storedRules = RoomMatesRule.LoadEntries(null, "^old-trigger$", (int)Property.Chamber);
Check(storedRules.Count, 1);
Check(storedRules[0], new RoomMatesEntry { Pattern = "^old-trigger$", Property = (int)Property.Chamber });
Check(RoomMatesRule.LoadEntries([], "^old-trigger$", (int)Property.Chamber).Count, 0);
Check(RoomMatesRule.LoadEntries(null, "[", (int)Property.Chamber).Count, 0);
Check(RoomMatesRule.LoadEntries(null, "^old-trigger$", 99).Count, 0);
storedRules.Add(new() { Pattern = "^second-trigger$", Property = (int)Property.Apartment });
storedRules.Add(new() { Pattern = "^old-trigger$", Property = (int)Property.Private });
var chamberToggle = new Request(Route.Access, Property.Chamber, Intent.Toggle, TellTriggered: true);
var apartmentToggle = chamberToggle with { Property = Property.Apartment };
var privateToggle = chamberToggle with { Property = Property.Private };
var active = RoomMatesRule.CompileEnabled(storedRules);
Check<Request?>(RoomMatesRule.FirstMatch(active, true, "old-trigger"), chamberToggle);
Check<Request?>(RoomMatesRule.FirstMatch(active, true, "second-trigger"), apartmentToggle);
Check<Request?>(RoomMatesRule.FirstMatch(active, true, "miss"), null);
Check<Request?>(RoomMatesRule.FirstMatch(active, false, "second-trigger"), null);
storedRules[0] = storedRules[0] with { Enabled = false };
Check<Request?>(RoomMatesRule.FirstMatch(RoomMatesRule.CompileEnabled(storedRules), true, "old-trigger"), privateToggle);
storedRules[1] = storedRules[1] with { Pattern = "^edited-trigger$" };
var serialized = System.Text.Json.JsonSerializer.Serialize(storedRules);
var reloaded = RoomMatesRule.LoadEntries(System.Text.Json.JsonSerializer.Deserialize<List<RoomMatesEntry>>(serialized), null, 0);
Check(reloaded.Count, 3);
Check(reloaded[0].Enabled, false);
Check(reloaded[1], storedRules[1]);
Check<Request?>(RoomMatesRule.FirstMatch(RoomMatesRule.CompileEnabled(reloaded), true, "edited-trigger"), apartmentToggle);
Check<Request?>(RoomMatesRule.FirstMatch(RoomMatesRule.CompileEnabled(reloaded), true, "second-trigger"), null);
reloaded.RemoveAt(2);
Check<Request?>(RoomMatesRule.FirstMatch(RoomMatesRule.CompileEnabled(reloaded), true, "old-trigger"), null);
Check(RoomMatesRule.LoadEntries([new() { Pattern = "ok", Property = 99 }], null, 0).Count, 0);
Check(RoomMatesRule.LoadEntries(Enumerable.Repeat(storedRules[0], 40).ToList(), null, 0).Count, RoomMatesRule.MaxRules);
Check(CommandReference.IsHelpRequest("help"), true);
Check(CommandReference.IsHelpRequest("  HELP "), true);
Check(CommandReference.IsHelpRequest("housing help"), false);
Check(CommandReference.IsHelpRequest("help extra"), false);
var helpLines = CommandReference.ChatLines().ToArray();
Check(string.Join(", ", CommandReference.Sections.Select(section => section.Name)), "General, Housing, Room mates, Guest Remote, Friend List, Zone Quantity, Overlay Tool, Hair Collision (prototype), Seam Fix (experimental)");
Check(helpLines[0], "General");
Check(helpLines.Contains("Housing"), true);
Check(helpLines.Contains("Room mates"), true);
Check(helpLines.Any(line => line.StartsWith("/xivkit help:")), true);
Check(helpLines.Any(line => line.StartsWith("/xivkit housing brightness 0:")), true);
Check(helpLines.Any(line => line.Contains("/xivkit housing chamber lock")), true);
foreach (var entry in CommandReference.Sections.SelectMany(section => section.Entries))
{
    Check(helpLines.Any(line => line.StartsWith(entry.Command + ":")), true);
    if (entry.Command != CommandReference.Help && entry.Command.StartsWith(CommandReference.Root, StringComparison.Ordinal))
        Check(Routes.Parse(entry.Command[CommandReference.Root.Length..].Replace("<name>", "Sample-Door")).Route != Route.Help, true);
}
Check(Routes.Parse(" GUEST "), new Request(Route.GuestPanel));
Check(Routes.Parse("guest send"), new Request(Route.NamedGuestPanel, GuestRemoteName: "send"));
Check(Routes.Parse("GuEsT   Sample-Door"), new Request(Route.NamedGuestPanel, GuestRemoteName: "Sample-Door"));
Check(Routes.Parse("guest \"Sample-Door\""), new Request(Route.Help));
Check(Routes.Parse("guest Sample Door"), new Request(Route.Help));
Check(Routes.Parse("guest /tell"), new Request(Route.Help));
Check(Routes.CanRun(Route.NamedGuestPanel, false), true);
Check(Routes.CanRun(Route.GuestPanel, false), true);
Check(helpLines.Any(line => line.StartsWith("/xivkit guest:")), true);

var guestSetting = new GuestTell { Recipient = "Sample Friend@World", Trigger = "Porch lantern" };
Check(GuestTellCommand.TryBuild(guestSetting, out var guestTell, out var guestError), true);
Check(guestTell, "/tell Sample Friend@World Porch lantern");
Check(guestError, "");
Check(GuestTellCommand.TryBuild(guestSetting with
    { Recipient = "  O'Name Test-Name@World2  ", Trigger = " two words! " }, out guestTell, out _), true);
Check(guestTell, "/tell O'Name Test-Name@World2 two words!");
foreach (var recipient in new[] { "Sample Friend", "Sample@World", "<t>", "Sample Friend@World extra",
    "Sample Friend@@World", "Sample Friend@World\n", "Sample\tFriend@World", "/echo Sample Friend@World" })
{
    Check(GuestTellCommand.TryBuild(guestSetting with { Recipient = recipient }, out guestTell, out _), false);
    Check(guestTell, "");
}
foreach (var trigger in new[] { "", "  ", "\nanything", "one\rtwo", "one\0two", "one\u2028two", "<t>",
    " /logout", "one\u202Etwo", new string('a', 121) })
{
    Check(GuestTellCommand.TryBuild(guestSetting with { Trigger = trigger }, out guestTell, out _), false);
    Check(guestTell, "");
}
Check(GuestTellCommand.TryBuild(null, out _, out _), false);
Check(GuestTellCommand.TryBuild(new GuestTell(), out _, out _), false);

var guestSlots = new HashSet<GuestButton> { GuestButton.Brightness };
foreach (var property in Enum.GetValues<Property>())
{
    var (lockButton, unlockButton) = GuestTellCommand.AccessButtons(property);
    Check(guestSlots.Add(lockButton), true);
    Check(guestSlots.Add(unlockButton), true);
}
Check(guestSlots.Count, 9);
for (var level = 0; level <= 5; ++level)
{
    var slot = GuestTellCommand.BrightnessButton(level);
    Check(guestSlots.Add(slot), true);
    Check(GuestTellCommand.IsBrightnessPreset(slot), true);
}
Check(guestSlots.Count, 15);
Check((int)GuestButton.Brightness1, 9);
Check((int)GuestButton.Brightness5, 13);
Check((int)GuestButton.Brightness0, 14);
Check((int)GuestButton.Brightness, 0);
Check((int)GuestButton.ApartmentUnlock, 8);
Check(GuestTellCommand.IsBrightnessPreset(GuestButton.Brightness), false);
Check(GuestTellCommand.IsBrightnessPreset(GuestButton.ChamberUnlock), false);
var savedGuestButtons = new Dictionary<GuestButton, GuestTell>
{
    [GuestButton.Brightness] = guestSetting,
    [GuestButton.Brightness0] = guestSetting with { Trigger = "Dark lights" },
    [GuestButton.Brightness1] = guestSetting with { Trigger = "Dim lights" },
    [GuestButton.Brightness5] = guestSetting with { Trigger = "Bright lights" },
    [GuestButton.ChamberUnlock] = guestSetting,
    [GuestButton.FcLock] = guestSetting with { Recipient = "Other Friend@World", Trigger = "Close gate" },
};
var guestJson = System.Text.Json.JsonSerializer.Serialize(savedGuestButtons);
var reloadedGuestButtons = System.Text.Json.JsonSerializer.Deserialize<Dictionary<GuestButton, GuestTell>>(guestJson)!;
Check(reloadedGuestButtons[GuestButton.ChamberUnlock], guestSetting);
Check(reloadedGuestButtons[GuestButton.FcLock], savedGuestButtons[GuestButton.FcLock]);
Check(reloadedGuestButtons.ContainsKey(GuestButton.ChamberLock), false);
Check(reloadedGuestButtons[GuestButton.Brightness], guestSetting);
Check(reloadedGuestButtons[GuestButton.Brightness0].Trigger, "Dark lights");
Check(reloadedGuestButtons[GuestButton.Brightness1].Trigger, "Dim lights");
Check(reloadedGuestButtons[GuestButton.Brightness5].Trigger, "Bright lights");
Check(reloadedGuestButtons.ContainsKey(GuestButton.Brightness2), false);
var sharedEntry = new RoomMatesEntry { Property = (int)Property.Private, Pattern = "TestPear", SharedTrigger = true };
var sharedSource = guestSetting with { Trigger = sharedEntry.Pattern };
var sharedEntriesJson = System.Text.Json.JsonSerializer.Serialize(new[] { sharedEntry });
var sharedEntries = RoomMatesRule.LoadEntries(
    System.Text.Json.JsonSerializer.Deserialize<List<RoomMatesEntry>>(sharedEntriesJson), null, 0);
Check(sharedEntries.Single(), sharedEntry);
var sharedRules = RoomMatesRule.CompileEnabled(sharedEntries);
for (var level = TriggerFamily.AccessToggle; level <= 5; level++)
{
    var generated = GuestTellCommand.SharedTell(sharedSource, level);
    var expected = level == TriggerFamily.AccessToggle ? sharedEntry.Pattern : sharedEntry.Pattern + level;
    Check(generated?.Trigger, expected);
    Check(GuestTellCommand.TryBuild(generated, out var tell, out _), true);
    Check(tell, $"/tell {sharedSource.Recipient} {expected}");
    Check<Request?>(RoomMatesRule.FirstMatch(sharedRules, true, expected),
        level == TriggerFamily.AccessToggle ? new(Route.Access, Property.Private, TellTriggered: true)
            : new(Route.Brightness, Property.Private, TellTriggered: true, BrightnessLevel: level));
    Check<Request?>(RoomMatesRule.FirstMatch(sharedRules, false, expected), null);
}
foreach (var nonmatch in new[] { "testpear", "TestPear00", "TestPear6", "TestPear10", "xTestPear", "TestPear2 ", "TestPear+2", "TestPear２", "TestPear2x" })
    Check<Request?>(RoomMatesRule.FirstMatch(sharedRules, true, nonmatch), null);
foreach (var invalid in new[] { "", "^TestPear$", "Test Pear", "TestPear3", "/echo", "TestPear\n", new string('A', 49) })
    Check(RoomMatesRule.Create(invalid, Property.Private, shared: true), null);
Check(TriggerFamily.IsWord("Blue9_Pear"), true);
Check(GuestTellCommand.SharedTell(sharedSource, 6), null);
Check(GuestTellCommand.SharedTell(sharedSource, -2), null);
Check(GuestTellCommand.SharedTell(null, 2), null);
Check(GuestTellCommand.SharedTell(guestSetting, 2), null);
Check(RoomMatesRule.CompileEnabled([sharedEntry with { Enabled = false }]).Length, 0);
Check<Request?>(RoomMatesRule.FirstMatch(RoomMatesRule.CompileEnabled(
    [new() { Pattern = "TestPear", Property = (int)Property.Apartment }, sharedEntry]), true, "TestPear3"), apartmentToggle);
foreach (var level in Enumerable.Range(TriggerFamily.AccessToggle, 7))
{
    var word = TriggerFamily.ForLevel(sharedEntry.Pattern, level)!;
    var loud = RoomMatesRule.FirstMatch(sharedRules, true, word, false);
    var quiet = RoomMatesRule.FirstMatch(sharedRules, true, word, true);
    Check(loud?.HideOriginal, false);
    Check(quiet?.HideOriginal, true);
    Check(quiet?.Request, loud?.Request);
    Check(RoomMatesRule.FirstMatch(sharedRules, false, word, true), null);
}
Check(RoomMatesRule.FirstMatch(sharedRules, true, "regular DM", true), null);
Check(RoomMatesRule.FirstMatch(sharedRules, true, "TestPear20", true), null);
Check(RoomMatesRule.FirstMatch(RoomMatesRule.CompileEnabled([sharedEntry with { Enabled = false }]),
    true, "TestPear", true), null);
var regexFirst = RoomMatesRule.CompileEnabled([new() { Pattern = "TestPear", Property = (int)Property.Apartment }, sharedEntry]);
Check(RoomMatesRule.FirstMatch(regexFirst, true, "TestPear3", true)?.HideOriginal, false);
Check(RoomMatesRule.FirstMatch(regexFirst, true, "TestPear3", true)?.Request, apartmentToggle);
var remoteWord = sharedSource with { Trigger = "RemoteDoor" };
foreach (var level in Enumerable.Range(TriggerFamily.AccessToggle, 7))
{
    var word = TriggerFamily.ForLevel(sharedEntry.Pattern, level)!;
    var outgoing = TriggerFamily.ForLevel(remoteWord.Trigger, level)!;
    Check(RoomMatesRule.ShouldQuietOutgoing(true, sharedRules, remoteWord, word), true);
    Check(RoomMatesRule.ShouldQuietOutgoing(true, [], remoteWord, outgoing), true);
    Check(RoomMatesRule.ShouldQuietOutgoing(false, sharedRules, remoteWord, outgoing), false);
    Check(RoomMatesRule.FirstMatch(sharedRules, false, word, true), null);
}
foreach (var nonmatch in new[] { "remotedoor", "RemoteDoor00", "RemoteDoor6", "RemoteDoor22", "RemoteDoor3 ", "Hello RemoteDoor", "RemoteDoor please", "regular DM" })
    Check(RoomMatesRule.ShouldQuietOutgoing(true, sharedRules, remoteWord, nonmatch), false);
Check(RoomMatesRule.ShouldQuietOutgoing(true, [RoomMatesRule.Create(".*", Property.Chamber)!], null, "regular DM"), false);
Check(RoomMatesRule.ShouldQuietOutgoing(true, [], remoteWord with { Recipient = "bad" }, "RemoteDoor"), false);
Check(RoomMatesRule.ShouldQuietOutgoing(true, [], remoteWord with { Trigger = ".*" }, "RemoteDoor"), false);
Check(RoomMatesRule.ShouldQuietOutgoing(true, [], null, "RemoteDoor"), false);

var migrated = GuestRemoteProfiles.Load(null, savedGuestButtons, true, remoteWord);
Check(migrated.Count, 1);
Check(migrated[0].Name, "RemoteDoor");
Check(migrated[0].Shared, remoteWord);
Check(migrated[0].UseShared, true);
foreach (var (slot, tell) in savedGuestButtons)
    Check(migrated[0].Tells[slot], tell);
Check(ReferenceEquals(migrated[0].Tells, savedGuestButtons), false);
Check(GuestRemoteProfiles.Load(null, savedGuestButtons, false, remoteWord)[0].Name, "Default");
Check(GuestRemoteProfiles.Load(null, savedGuestButtons, false, remoteWord)[0].UseShared, false);
Check(GuestRemoteProfiles.Load(null, savedGuestButtons, false, remoteWord)[0].Shared, remoteWord);
Check(GuestRemoteProfiles.Load(null, null, true, null).Count, 0);
Check(GuestRemoteProfiles.Load([], savedGuestButtons, true, remoteWord).Count, 0);

var second = new GuestRemoteProfile { Name = "Second_Door", Shared = remoteWord with { Trigger = "SampleGate" } };
Check(GuestRemoteProfiles.NameAvailable(migrated, "remotedoor"), false);
Check(GuestRemoteProfiles.NameAvailable(migrated, "REMOTEDOOR", migrated[0]), true);
Check(GuestRemoteProfiles.NameAvailable(migrated, "Second_Door"), true);
foreach (var badName in new[] { "", "a b", "a\tb", "a/b", "-door", "door##", "door\n", "\"door\"", new string('a', 49) })
    Check(GuestRemoteProfiles.IsName(badName), false);
Check(GuestRemoteProfiles.IsName(new string('a', 48)), true);
migrated.Add(second);
Check(GuestRemoteProfiles.Find(migrated, "second_door"), second);
Check(GuestRemoteProfiles.Find(migrated, "Second"), null);
Check(second.Tells.Count, 0);
second.Tells[GuestButton.Brightness0] = guestSetting with { Trigger = "Second dark" };
Check(migrated[0].Tells[GuestButton.Brightness0], savedGuestButtons[GuestButton.Brightness0]);
second.Name = "SideDoor";
Check(GuestRemoteProfiles.Find(migrated, "Second_Door"), null);
Check(GuestRemoteProfiles.Find(migrated, "sidedoor"), second);
Check(second.Shared?.Trigger, "SampleGate");
var profileJson = System.Text.Json.JsonSerializer.Serialize(migrated);
var restored = GuestRemoteProfiles.Load(
    System.Text.Json.JsonSerializer.Deserialize<List<GuestRemoteProfile>>(profileJson), savedGuestButtons, false, remoteWord);
Check(restored.Count, 2);
Check(restored[1].Name, "SideDoor");
Check(restored[1].Tells[GuestButton.Brightness0].Trigger, "Second dark");
Check(restored[0].Tells[GuestButton.Brightness0], savedGuestButtons[GuestButton.Brightness0]);
Check(restored[1].Shared?.Trigger, "SampleGate");
Check(restored[0].Shared, remoteWord);
var remoteSnapshot = GuestRemoteProfiles.SharedTells(restored);
Check(remoteSnapshot.Length, 2);
foreach (var level in Enumerable.Range(TriggerFamily.AccessToggle, 7))
{
    Check(RoomMatesRule.ShouldQuietOutgoingForRemotes(true, [], remoteSnapshot,
        TriggerFamily.ForLevel("RemoteDoor", level)!), true);
    Check(RoomMatesRule.ShouldQuietOutgoingForRemotes(true, [], remoteSnapshot,
        TriggerFamily.ForLevel("SampleGate", level)!), true);
}
Check(RoomMatesRule.ShouldQuietOutgoingForRemotes(true, [], remoteSnapshot, "SideDoor"), false);
Check(RoomMatesRule.ShouldQuietOutgoingForRemotes(true, [], remoteSnapshot, "SampleGate please"), false);
Check(RoomMatesRule.ShouldQuietOutgoingForRemotes(true, [], remoteSnapshot, "samplegate0"), false);
Check(RoomMatesRule.ShouldQuietOutgoingForRemotes(false, [], remoteSnapshot, "SampleGate0"), false);
restored[1].UseShared = false;
Check(GuestRemoteProfiles.SharedTells(restored).Length, 1);
Check(RoomMatesRule.ShouldQuietOutgoingForRemotes(true, [], GuestRemoteProfiles.SharedTells(restored), "SampleGate0"), false);
restored.RemoveAt(0);
Check(GuestRemoteProfiles.SharedTells(restored).Length, 0);
Check(helpLines.Any(line => line.StartsWith("/jfl:")), true);
var friendDefaults = new FriendListSettings();
Check(friendDefaults.Enabled, false);
Check(friendDefaults.BackgroundRefresh, true);
Check(friendDefaults.RefreshOnOpen, false);
Check(friendDefaults.IntervalMinutes, 10);
Check(friendDefaults.OnlineFirst, true);
var poll = new FriendRefreshClock();
Check(poll.Poll(0, false, 10), false);
Check(poll.Poll(100, true, 10), true);
poll.Attempt(100, 10, true);
Check(poll.Accepted, (long?)100);
Check(poll.CanRequest(30099), false);
Check(poll.CanRequest(101, automatic: false), true);
Check(poll.CanRequest(30099, automatic: false), true);
Check(poll.CanRequest(101, automatic: true), false);
Check(poll.CanRequest(30100), true);
Check(poll.Poll(600099, true, 10), false);
Check(poll.Poll(600100, true, 10), true);
poll.Defer(600100);
Check(poll.Waiting, true);
Check(poll.Poll(615099, true, 10), false);
Check(poll.Poll(615100, true, 10), true);
poll.Attempt(615100, 10, false);
Check(poll.Accepted, (long?)100);
Check(poll.Waiting, false);
Check(poll.Poll(1215099, true, 10), false);
Check(poll.Poll(1215100, true, 10), true);
poll.Attempt(1215100, 5, true);
Check(poll.Poll(1515099, true, 5), false);
Check(poll.Poll(1515100, true, 5), true);
poll.Attempt(1515100, 5, true);
Check(poll.Poll(1515101, false, 5), false);
Check(poll.Poll(1515102, true, 5), false);
Check(poll.Poll(1515103, true, 10), false);
Check(poll.Seconds(1515103), 600L);
Check(FriendRefreshClock.Minutes(-1), 10);
Check(FriendRefreshClock.Minutes(1), 10);
Check(FriendRefreshClock.Minutes(5), 5);
poll.Reset();
Check(poll.Accepted, (long?)null);
Check(poll.Poll(9_000_000, true, 10), true);
poll.Attempt(9_000_000, 10, true);
Check(poll.Poll(12_000_000, true, 10), true);
poll.Attempt(12_000_000, 10, true);
Check(poll.Poll(12_000_001, true, 10), false); // no catch-up burst
Check(poll.Seconds(12_000_001), 600L);
var savedFriend = System.Text.Json.JsonSerializer.Deserialize<FriendListSettings>(
    System.Text.Json.JsonSerializer.Serialize(new FriendListSettings { Enabled = true, IntervalMinutes = 5, RefreshOnOpen = true }))!;
Check(savedFriend.Enabled, true);
Check(savedFriend.IntervalMinutes, 5);
Check(savedFriend.RefreshOnOpen, true);
Check(FriendRefreshClock.AllowsStatusName("Away from Keyboard"), true);
Check(FriendRefreshClock.AllowsStatusName("Online"), true);
Check(FriendRefreshClock.AllowsStatusName("Viewing Cutscene"), false);
Check(FriendRefreshClock.AllowsStatusName("In Duty"), false);
Check(FriendRefreshClock.AllowsStatusName("Offline"), false);
Check(FriendRefreshClock.AllowsStatusName("Disconnected"), false);
Check(FriendRefreshClock.AllowsStatusName(""), false);
var friendNotice = new FriendNotice();
Check(friendNotice.TextAt(100), (string?)null);
friendNotice.Show(100, "Requested");
Check(friendNotice.TextAt(100), "Requested");
Check(friendNotice.TextAt(5099), "Requested");
Check(friendNotice.TextAt(5100), (string?)null);
friendNotice.Show(5200, "Again");
Check(friendNotice.TextAt(10199), "Again");
Check(friendNotice.TextAt(10200), (string?)null);
friendNotice.Show(10300, "Third");
friendNotice.Clear();
Check(friendNotice.TextAt(10301), (string?)null);

var crossQueue = new CrossWorldRefreshQueue(() => 5_000);
Check(CrossWorldRefreshQueue.Eligible(1, 1, 1, true, false), false);
Check(CrossWorldRefreshQueue.Eligible(2, 0, 1, false, false), true);
Check(CrossWorldRefreshQueue.Eligible(1, 2, 1, true, false), true);
Check(CrossWorldRefreshQueue.Eligible(1, 0, 1, false, false), false);
Check(CrossWorldRefreshQueue.Eligible(2, 2, 1, true, true), false);
Check(CrossWorldRefreshQueue.Eligible(2, 2, 0, true, false), false);
Check(crossQueue.Start(new ulong[] { 0, 123, 123, 456, 789 }), true);
Check(crossQueue.Total, 3);
Check(crossQueue.Remaining, 3);
Check(crossQueue.Start(new ulong[] { 999 }), false);
Check(crossQueue.TryTake(100, out var crossId), true);
Check(crossId, 123UL);
crossQueue.MarkRequested();
Check(crossQueue.Requested, 1);
Check(crossQueue.TryTake(5_099, out crossId), false);
Check(crossQueue.TryTake(5_100, out crossId), true);
Check(crossId, 456UL);
Check(crossQueue.TryTake(100_000, out crossId), true);
Check(crossId, 789UL);
Check(crossQueue.Active, false);
Check(crossQueue.TryTake(100_000, out crossId), false);
Check(crossQueue.Start(new ulong[] { 321 }), true);
Check(crossQueue.TryTake(100_001, out crossId), false);
crossQueue.Cancel();
Check(crossQueue.Active, false);
Check(crossQueue.Total, 0);
crossQueue.NoteManualRequest(110_000);
Check(crossQueue.Start(new ulong[] { 1, 2 }), true);
Check(crossQueue.TryTake(114_999, out crossId), false);
Check(crossQueue.TryTake(115_000, out crossId), true);
Check(crossId, 1UL);
crossQueue.Cancel();
Check(crossQueue.Start(Enumerable.Range(1, 500).Select(i => (ulong)i)), true);
Check(crossQueue.Total, 200);
crossQueue.Cancel();
Check(crossQueue.Start(new ulong[] { 0 }), false);
var delays = new Queue<int>(new[] { 4_000, 6_000, 4_500 });
var jitter = new CrossWorldRefreshQueue(() => delays.Dequeue());
Check(jitter.Start(new ulong[] { 1, 2, 3 }), true);
Check(jitter.TryTake(100, out _), true);
Check(jitter.TryTake(4099, out _), false);
Check(jitter.TryTake(4100, out _), true);
Check(jitter.TryTake(10099, out _), false);
Check(jitter.TryTake(10100, out _), true);
Check(jitter.Active, false);

var appearance = new FriendListSettings();
Check(appearance.DefaultColor(true), new System.Numerics.Vector3(.78f, .96f, .78f));
Check(appearance.DefaultColor(false), new System.Numerics.Vector3(.58f, .58f, .58f));
appearance.SetDefaultColor(true, new(.9f, .3f, .8f));
appearance.SetDefaultColor(false, new(.2f, .4f, .6f));
Check(appearance.NameColor(true, null), new System.Numerics.Vector4(.9f, .3f, .8f, 1));
Check(appearance.NameColor(false, null), new System.Numerics.Vector4(.2f, .4f, .6f, 1));
Check(appearance.NameColor(true, new FriendDecoration { Note = "Sample", UseCustomColor = false }), appearance.NameColor(true, null));
Check(appearance.NameColor(false, new FriendDecoration { R = 1, G = 0, B = .5f }), new System.Numerics.Vector4(1, 0, .5f, .6f));
Check(appearance.EffectiveGroup("100:200", 1), 1);
Check(appearance.SetLocalGroup("100:200", 5), true);
Check(appearance.EffectiveGroup("100:200", 1), 5);
Check(appearance.EffectiveGroup("101:200", 1), 1);
Check(appearance.SetLocalGroup("100:200", 8), false);
Check(appearance.SetLocalGroup("100:200", -1), false);
Check(appearance.SetLocalGroup("100:200", 5), false);
Check(appearance.SetLocalGroup("100:201", 0), true);
Check(appearance.EffectiveGroup("100:201", 1), 0);
var savedAppearance = System.Text.Json.JsonSerializer.Deserialize<FriendListSettings>(
    System.Text.Json.JsonSerializer.Serialize(appearance))!;
Check(savedAppearance.NameColor(true, null), appearance.NameColor(true, null));
Check(savedAppearance.NameColor(false, null), appearance.NameColor(false, null));
Check(savedAppearance.EffectiveGroup("100:200", 2), 5);
Check(savedAppearance.EffectiveGroup("100:201", 3), 0);
Check(savedAppearance.SetLocalGroup("100:200", null), true);
Check(savedAppearance.EffectiveGroup("100:200", 2), 2);
Check(savedAppearance.SetLocalGroup("100:200", null), false);
savedAppearance.ResetColors();
Check(savedAppearance.DefaultColor(true), new System.Numerics.Vector3(.78f, .96f, .78f));
Check(savedAppearance.DefaultColor(false), new System.Numerics.Vector3(.58f, .58f, .58f));
var oldAppearance = System.Text.Json.JsonSerializer.Deserialize<FriendListSettings>(
    """{"Decorations":{"100:200":{"R":0.4,"G":0.5,"B":0.6,"Note":"Sample"}}}""")!;
Check(oldAppearance.DefaultColor(true), new System.Numerics.Vector3(.78f, .96f, .78f));
Check(oldAppearance.NameColor(true, oldAppearance.Decorations["100:200"]), new System.Numerics.Vector4(.4f, .5f, .6f, 1));
Check(oldAppearance.EffectiveGroup("100:200", 7), 7);
oldAppearance.SetDefaultColor(true, new(float.NaN, -4, 2));
Check(oldAppearance.DefaultColor(true), new System.Numerics.Vector3(.78f, 0, 1));
Check(string.Join(",", new[] { 0, 7, 3, 1, 2, 4, 6, 5 }.OrderBy(FriendListSettings.GroupSortKey)), "1,2,3,4,5,6,7,0");
Check(FriendListSettings.GroupSortKey(-1), 8);
Check(FriendListSettings.GroupSortKey(8), 8);
Check(FriendListSettings.GroupSortKey(appearance.EffectiveGroup("100:200", 0)), 5);
Check(FriendListSettings.GroupSortKey(appearance.EffectiveGroup("100:201", 1)), 8);
var sampleGroups = new[] { (Online: false, Group: 1), (Online: true, Group: 0), (Online: true, Group: 1), (Online: false, Group: 0) };
Check(string.Join(",", sampleGroups.OrderBy(r => !r.Online).ThenBy(r => FriendListSettings.GroupSortKey(r.Group)).Select(r => $"{r.Online}:{r.Group}")), "True:1,True:0,False:1,False:0");
var quantity = new JTweaks.Display.ZoneQuantitySettings();
Check(quantity.Enabled, false);
Check(quantity.Default, 0u);
Check(quantity.Target(0), (uint?)null);
Check(quantity.Target(100), (uint?)0);
quantity.Default = 3;
quantity.Overrides[100] = 5;
Check(quantity.Target(100), (uint?)5);
Check(quantity.Target(101), (uint?)3);
Check(JTweaks.Display.ZoneQuantitySettings.Label(0), "Automatic");
Check(JTweaks.Display.ZoneQuantitySettings.Label(5), "Minimum");
Check(JTweaks.Display.ZoneQuantitySettings.Valid(6), false);
quantity.Overrides[102] = 9;
Check(quantity.Target(102), (uint?)null);
var quantityCopy = System.Text.Json.JsonSerializer.Deserialize<JTweaks.Display.ZoneQuantitySettings>(
    System.Text.Json.JsonSerializer.Serialize(quantity))!;
Check(quantityCopy.Target(100), (uint?)5);
Check(quantityCopy.Target(101), (uint?)3);
quantityCopy.Overrides.Remove(100);
Check(quantityCopy.Target(100), (uint?)3);
var quantityPlanner = new JTweaks.Display.ZoneQuantityPlanner();
Check(quantityPlanner.Plan(false, 100, 5, 0), false);
Check(quantityPlanner.Plan(true, 100, 5, 100), false);
Check(quantityPlanner.Plan(true, 100, 5, 599), false);
Check(quantityPlanner.Plan(true, 100, 5, 600), true);
Check(quantityPlanner.Plan(true, 100, 5, 700), false);
Check(quantityPlanner.Plan(false, 100, 5, 800), false);
Check(quantityPlanner.Plan(true, 101, 3, 900), false);
Check(quantityPlanner.Plan(true, 101, 3, 1399), false);
Check(quantityPlanner.Plan(true, 101, 3, 1400), true);
Check(quantityPlanner.Plan(true, 100, 5, 1500), false);
Check(quantityPlanner.Plan(true, 100, 5, 2000), true);
Check(quantityPlanner.Plan(true, 100, 2, 2100), false);
Check(quantityPlanner.Plan(true, 100, 2, 2600), true);
quantityPlanner.Reset();
Check(quantityPlanner.Plan(true, 100, 2, 2700), false);
Check(quantityPlanner.Plan(true, 100, 2, 3200), true);
Check(quantityPlanner.Plan(true, 0, 5, 3500), false);
Check(helpLines.Any(line => line.StartsWith("/xivkit quantity:")), true);
Check(Routes.Parse("  QuAnTiTy "), new Request(Route.ZoneQuantityPanel));
Check(Routes.Parse("quantity extra"), new Request(Route.Help));
Check(Routes.CanRun(Route.ZoneQuantityPanel, false), true);
Console.WriteLine($"{checks} menu, command, access, Room mates, Guest Remote, Friend List and Zone Quantity checks passed.");
