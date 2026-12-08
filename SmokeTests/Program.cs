using FishMemories;
using System.Numerics;
using System.Text.Json;

var folder = Path.Combine(Path.GetTempPath(), "fish-memories-smoke-" + Guid.NewGuid().ToString("N"));
var path = Path.Combine(folder, "fish-memories.json");
void Check(bool passed, string name)
{
    if (!passed) throw new Exception(name);
    Console.WriteLine("PASS: " + name);
}
try
{
    var pin = PlaqueLayout.Stabilize(new(100.48f, 60.51f), null);
    Check(pin == new Vector2(100, 61) && PlaqueLayout.Stabilize(new(100.53f, 60.49f), pin) == pin,
        "tiny projection changes do not move the plaque by a pixel");
    Check(PlaqueLayout.Stabilize(new(102.4f, 60.49f), pin) == new Vector2(102, 61),
        "plaque follows camera movement without shifting an unchanged axis");
    Check(PlaqueLayout.CenteredLineX(pin.X, 42.8f) == 79 && PlaqueLayout.CenteredLineX(pin.X, 43.8f) == 78,
        "all text lines use integer offsets from the same plaque center");
    var anchor = new AquariumAnchor(1, 123, 7, 0, 0, 0);
    Check(PlaqueMount.TryFit(new(1, 2, 3), new(.9f, 2, 3), new(1.1f, 2, 3),
        new(1, 2.1f, 3), new(1, 1.9f, 3), out var fitted) && fitted is { RightX: > .99f, Z: > 3 },
        "vertical surface fit yields a level front-facing plaque slightly above the surface");
    Check(!PlaqueMount.TryFit(new(1, 0, 3), new(.9f, 0, 3), new(1.1f, 0, 3),
        new(1, 0, 2.9f), new(1, 0, 3.1f), out _),
        "horizontal surfaces do not get a mount");
    Check(!PlaqueMount.TryFit(new(1, 2, 3.1f), new(.9f, 2, 3), new(1.1f, 2, 3),
        new(1, 2.1f, 3), new(1, 1.9f, 3), out _),
        "layered geometry is not treated as a flat panel");
    var front = new Vector2[] { new(10, 10), new(130, 23), new(115, 63), new(12, 72) };
    Check(PlaqueProjection.TryCreate(front, out var projection) &&
        Vector2.Distance(projection.Map(0, 0), front[0]) < .001f &&
        Vector2.Distance(projection.Map(1, 0), front[1]) < .001f &&
        Vector2.Distance(projection.Map(1, 1), front[2]) < .001f &&
        Vector2.Distance(projection.Map(0, 1), front[3]) < .001f,
        "oblique view maps plaque artwork to all four corners");
    Check(!PlaqueProjection.TryCreate([front[1], front[0], front[3], front[2]], out _),
        "back of mounted plaque is not drawn");
    var lowered = fitted! with { VerticalOffset = -.55f };
    var loweredSave = JsonSerializer.Deserialize<PlaqueMount>(JsonSerializer.Serialize(lowered));
    Check(loweredSave == lowered && lowered.IsValid() && lowered.RightX == fitted.RightX &&
        lowered.Center().X == fitted.Center().X && lowered.Center().Z == fitted.Center().Z &&
        MathF.Abs(lowered.Center().Y - fitted.Center().Y + .55f) < .001f,
        "vertical adjustment saves and lowers the plaque without changing its angle or depth");
    Check(!(lowered with { VerticalOffset = -2f }).IsValid(), "out-of-range vertical adjustment is rejected");
    var shifted = lowered with { RightX = .6f, RightZ = .8f, HorizontalOffset = -.5f };
    var unshifted = shifted with { HorizontalOffset = 0 };
    var shift = shifted.Center() - unshifted.Center();
    Check(shifted.IsValid() && Vector3.Distance(shift, new(-.3f, 0, -.4f)) < .001f &&
        JsonSerializer.Deserialize<PlaqueMount>(JsonSerializer.Serialize(shifted)) == shifted,
        "horizontal adjustment saves and follows the plaque surface without changing height");
    Check(!(shifted with { HorizontalOffset = float.NaN }).IsValid() &&
        !(shifted with { HorizontalOffset = 2f }).IsValid(), "invalid horizontal adjustments are rejected");
    var recessed = shifted with { DepthOffset = -.30f };
    var recess = recessed.Center() - shifted.Center();
    Check(recessed.IsValid() && Vector3.Distance(recess, new(.24f, 0, -.18f)) < .001f &&
        MathF.Abs(Vector3.Dot(recess, new(shifted.RightX, 0, shifted.RightZ))) < .001f &&
        JsonSerializer.Deserialize<PlaqueMount>(JsonSerializer.Serialize(recessed)) == recessed,
        "depth adjustment moves perpendicular to the surface and survives a save round-trip");
    Check(!(recessed with { DepthOffset = float.NaN }).IsValid() &&
        !(recessed with { DepthOffset = 1f }).IsValid(), "invalid depth adjustments are rejected");
    Check(PlaqueLayout.DimColor(0x7f604020, 50) == 0x7f302010 &&
        PlaqueLayout.DimColor(0xffd5e8ff, 100) == 0xffd5e8ff,
        "dimming scales RGB equally, keeps opacity, and preserves the original at 100 percent");
    var dimmed = anchor with { BrightnessPercent = 45 };
    Check(JsonSerializer.Deserialize<AquariumAnchor>(JsonSerializer.Serialize(dimmed)) == dimmed &&
        JsonSerializer.Deserialize<AquariumAnchor>("{}")!.BrightnessPercent == 100 &&
        !(dimmed with { BrightnessPercent = 10 }).IsValid(),
        "plaques retain a saved brightness and older files use full brightness");
    var mounted = anchor with { Mount = recessed };
    var shared = PlaqueShareCode.FromVisible("Aquarium demo", ["Pebblefin"], mounted);
    Check(shared.Placement.Mount is { HorizontalOffset: 0, VerticalOffset: 0, DepthOffset: 0 } &&
        Vector3.Distance(shared.Placement.Mount.Center(), recessed.Center()) < .001f &&
        shared.Placement.Position() == recessed.Center(), "sharing omits the private fallback and preserves effective placement");
    Check(PlaqueShareCode.TryEncode(shared, out var code) &&
        PlaqueShareCode.TryDecode(code, out var guest) && guest is not null &&
        guest.Lines.SequenceEqual(["Pebblefin"]) && guest.Placement == shared.Placement &&
        guest.Placement.VisibleFrom(1, 123, 7, recessed.Center()) &&
        !guest.Placement.VisibleFrom(1, 123, 8, recessed.Center()),
        "code round-trips the visible plaque and is restricted to the same room");
    var encodedJson = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(code[6..]));
    Check(!encodedJson.Contains("Giver") && !encodedJson.Contains("Memory") &&
        !PlaqueShareCode.TryDecode("FISH1:%%%broken", out _) &&
        !PlaqueShareCode.TryDecode(new string('a', PlaqueShareCode.MaxCodeChars + 1), out _) &&
        !PlaqueShareCode.TryEncode(shared with { Version = 9 }, out _) &&
        !PlaqueShareCode.TryEncode(shared with { Title = "Bad\nline" }, out _),
        "unknown versions, invalid sizes and data are refused; private fields are absent");
    var restored = JsonSerializer.Deserialize<AquariumAnchor>(JsonSerializer.Serialize(mounted));
    Check(restored == mounted && restored!.VisibleFrom(1, 123, 7, new(1, 2, 3)) &&
        !restored.VisibleFrom(1, 123, 8, new(1, 2, 3)) && (restored with { Mount = null }) == anchor,
        "mounted position and orientation reload with exact room gating and preserve legacy fallback");
    var physicalNames = PhysicalPlaque.Names([" Pebblefin\nTwo ", "Pearl", "Fin", "Dot", "Hidden"]);
    Check(physicalNames.SequenceEqual(["Pebblefin Two","Pearl","Fin","Dot","+ 1 more"]),
        "stage artwork preview is single-line and caps names visibly");
    Directory.CreateDirectory(folder);
    var stagePath = Path.Combine(folder, "stage-settings.json");
    File.WriteAllText(stagePath, JsonSerializer.Serialize(new { DefinitionLibraryPath = folder }));
    Check(PhysicalPlaque.GetStageFolder(stagePath) == Path.GetFullPath(folder),
        "export uses the configured Stagehand stage folder");
    var physicalAnchor = mounted with { Mount = new PlaqueMount(9,8,7,-1,0) };
    var testName = PhysicalPlaque.Export(folder, physicalAnchor, "Demo aquarium", physicalNames);
    var testAgain = PhysicalPlaque.Export(folder, physicalAnchor, "", ["Changed"]);
    Check(testName != testAgain && File.Exists(Path.Combine(folder,testAgain+".json")) &&
        !Directory.EnumerateFiles(folder,"*.tmp").Any(), "each export is atomic and never replaces an existing stage");
    using var stageFile = File.OpenRead(Path.Combine(folder,testName+".json"));
    Check(Stagehand.Definitions.StageDefinition.TryParseJSONStream(stageFile,out var physicalStage) &&
        physicalStage!.Info.Name == testName && physicalStage.FormatVersion == 2 &&
        physicalStage.Info.IntendedTerritoryType == physicalAnchor.Territory, "installed Stagehand library parses the exported stage");
    var physicalObject = (Stagehand.Definitions.Objects.BgObjectDefinition)physicalStage!.Objects["plaque"];
    var artwork = (Stagehand.Definitions.ModResources.EmbeddedModResourceDefinition)
        physicalStage.EmbeddedModpacks[physicalObject.ModpackId].ModdedResources[PhysicalPlaque.Paint];
    var texBytes = Stagehand.Definitions.ModResources.EmbeddedModResourceDefinition.DecompressDataBytes(
        artwork.CompressedDataBytes, artwork.CompressionScheme);
    Check(physicalObject.ModelGamePath == PhysicalPlaque.Model &&
        Math.Abs(Math.Abs(physicalObject.RotationPitchYawRollDegrees.Y)-180) < .001f &&
        Vector3.Distance(physicalObject.Position,new(9,8,7)) < .07f,
        "physical object is sized and oriented on the saved mount");
    var shortMount = physicalAnchor.Mount!;
    var tallMount = PhysicalPlaque.FitExportHeight(shortMount);
    Check(shortMount.Height == .24f && tallMount.Height == .54f && tallMount.Center() == shortMount.Center() &&
        tallMount.Width == shortMount.Width && PhysicalPlaque.FitExportHeight(shortMount with { Height = .60f }).Height == .60f,
        "taller guide preserves center, width, taller custom mounts, and original save");
    Check(Math.Abs(physicalObject.Scale.Y * 3.122631f - .54f) < .001f,
        "Stagehand receives the taller height from an existing short mount");
    const int texStart = 80;
    const int texSide = 512;
    var pix = texBytes.AsSpan(texStart,texSide*texSide*4);
    var sampleBackground = pix[(200*texSide+100)*4];
    var titlePixels = 0;
    for (var y=56;y<133;y++)
    for (var x=45;x<467;x++)
        if (pix[(y*texSide+x)*4+2] > 170) titlePixels++;
    Check(titlePixels > 500 && sampleBackground < 80 &&
        System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(texBytes.AsSpan(64)) == texBytes.Length-4,
        "real text is rasterized into the valid full-mip artwork");
    using var noTitleFile = File.OpenRead(Path.Combine(folder,testAgain+".json"));
    Check(Stagehand.Definitions.StageDefinition.TryParseJSONStream(noTitleFile, out var noTitleStage),
        "Stagehand accepts a plaque without an aquarium heading");
    var noTitleObject = (Stagehand.Definitions.Objects.BgObjectDefinition)noTitleStage!.Objects["plaque"];
    var noTitleArtwork = (Stagehand.Definitions.ModResources.EmbeddedModResourceDefinition)
        noTitleStage.EmbeddedModpacks[noTitleObject.ModpackId].ModdedResources[PhysicalPlaque.Paint];
    var noTitleBytes = Stagehand.Definitions.ModResources.EmbeddedModResourceDefinition.DecompressDataBytes(
        noTitleArtwork.CompressedDataBytes, noTitleArtwork.CompressionScheme);
    var noTitlePixels = noTitleBytes.AsSpan(texStart,texSide*texSide*4);
    var hiddenHeadingPixels = 0;
    var centeredFishPixels = 0;
    for (var y=55;y<149;y++)
    for (var x=44;x<468;x++)
        if (noTitlePixels[(y*texSide+x)*4+2] > 170) hiddenHeadingPixels++;
    for (var y=220;y<292;y++)
    for (var x=44;x<468;x++)
        if (noTitlePixels[(y*texSide+x)*4+2] > 170) centeredFishPixels++;
    Check(hiddenHeadingPixels == 0 && centeredFishPixels > 500,
        "hiding the title removes the heading and divider and centers the fish nickname");
    var buildSource = File.ReadAllText(Path.Combine(folder,testName+".json"));
    Check(!buildSource.Contains("Pebblefin") && !buildSource.Contains("House") && !buildSource.Contains("Giver") &&
        !buildSource.Contains("SourceDiskPath") && buildSource.Length < 100_000,
        "stage includes only rendered names and layout with no private fields or disk dependency");
    try { PhysicalPlaque.Build("Bad mount",anchor,"Title",["Fish"]); throw new Exception("Unplaced accepted"); }
    catch (ArgumentException) { Check(true,"physical export requires a saved mounted plaque"); }


    if (args.Length != 1) throw new ArgumentException("Pass the local game sqpack directory for the wooden frame test.");
    var game = new Lumina.GameData(args[0]);
    var portraitModel = game.GetFile<Lumina.Data.Files.MdlFile>(PhysicalPlaque.Model)
        ?? throw new Exception("Test portrait missing from the installed game.");
    var canvasOnly = WoodenInlay.CanvasOnly(portraitModel);
    var inlayPath = Path.Combine(folder,"canvas-model.mdl");
    File.WriteAllBytes(inlayPath, canvasOnly);
    var inlayModel = game.GetFileFromDisk<Lumina.Data.Files.MdlFile>(inlayPath,PhysicalPlaque.Model);
    Check(inlayModel?.Lods[0].MeshCount == 1 && portraitModel.Lods[0].MeshCount == 2,
        "wooden export removes the ornate mesh without changing the source model");
    var woodName = PhysicalPlaque.Export(folder,physicalAnchor,"Demo aquarium",["Pebblefin"],PlaqueFrame.Wooden,canvasOnly);
    using var woodFile = File.OpenRead(Path.Combine(folder,woodName+".json"));
    Check(Stagehand.Definitions.StageDefinition.TryParseJSONStream(woodFile,out var woodStage) &&
        woodStage!.Objects["plaque"] is Stagehand.Definitions.Objects.GroupDefinition g && g.Objects.Count == 2,
        "Stagehand reads the wooden plaque as one two-part group");
    var group = (Stagehand.Definitions.Objects.GroupDefinition)woodStage!.Objects["plaque"];
    var border = (Stagehand.Definitions.Objects.BgObjectDefinition)group.Objects["frame"];
    var panel = (Stagehand.Definitions.Objects.BgObjectDefinition)group.Objects["inlay"];
    Check(border.ModelGamePath == WoodenInlay.FrameModel && border.ModpackId.Length == 0 &&
        Math.Abs(border.Scale.Y * WoodenInlay.FrameHeight - .54f) < .001f &&
        panel.ModelGamePath == PhysicalPlaque.Model && panel.Position.Z > 0 &&
        group.Scale == Vector3.One && Math.Abs(Math.Abs(group.RotationPitchYawRollDegrees.Y)-180) < .001f,
        "the wood frame and artwork are aligned at the new taller height");
    var woodArt = woodStage.EmbeddedModpacks[panel.ModpackId].ModdedResources;
    var woodMesh = (Stagehand.Definitions.ModResources.EmbeddedModResourceDefinition)woodArt[PhysicalPlaque.Model];
    Check(woodArt.Count == 2 && woodArt.ContainsKey(PhysicalPlaque.Paint) &&
        Stagehand.Definitions.ModResources.EmbeddedModResourceDefinition.DecompressDataBytes(
            woodMesh.CompressedDataBytes,woodMesh.CompressionScheme).AsSpan().SequenceEqual(canvasOnly),
        "wooden export embeds the inlay geometry and original fish artwork");

    var roomCatalog = new AquariumCatalog(folder);
    var roomId = roomCatalog.GetOrCreateRoomStageId(physicalAnchor.Territory, physicalAnchor.House, physicalAnchor.Room);
    Check(roomId == new AquariumCatalog(folder).GetOrCreateRoomStageId(physicalAnchor.Territory, physicalAnchor.House, physicalAnchor.Room) &&
        roomId != roomCatalog.GetOrCreateRoomStageId(physicalAnchor.Territory, physicalAnchor.House + 1, physicalAnchor.Room) &&
        roomId != roomCatalog.GetOrCreateRoomStageId(physicalAnchor.Territory, physicalAnchor.House, (short)(physicalAnchor.Room + 1)),
        "different housing instances get different persistent stage IDs");

    var firstPlaque = new PhysicalPlaque.RoomPlaque(Guid.Empty, physicalAnchor, "Tank One", ["Minnow"], PlaqueFrame.Wooden);
    var secondPlaque = new PhysicalPlaque.RoomPlaque(Guid.NewGuid(),
        physicalAnchor with { Mount = new PlaqueMount(8, 8, 7, -1, 0) }, "", ["Loach"], PlaqueFrame.Ornate);
    try
    {
        PhysicalPlaque.ExportRoom(folder, roomId,
            [firstPlaque, secondPlaque with { Anchor = secondPlaque.Anchor with { House = physicalAnchor.House + 1 } }], canvasOnly, false);
        throw new Exception("Mixed rooms accepted");
    }
    catch (ArgumentException) { }
    // Make a 1.1.7-style stage with an editor-adjusted placement.
    var legacyRoomName = $"Fishies Room - {roomId:N}";
    var legacyPath = Path.Combine(folder, legacyRoomName + ".json");
    var legacyStage = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(folder, woodName + ".json")))!;
    legacyStage["Info"]!["Name"] = legacyRoomName;
    legacyStage["Info"]!["VersionString"] = "3";
    var legacyKey = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes($"{roomId:N}/{firstPlaque.Id:N}")).AsSpan(0, 16));
    var legacyGroup = legacyStage["Objects"]!["plaque"]!.DeepClone();
    legacyGroup["Position"]!["Y"] = 4.75f;
    var legacyInlay = legacyGroup["Objects"]!["inlay"]!;
    var originalPack = legacyInlay["ModpackId"]!.ToString();
    var legacyPack = "fishies-art-" + legacyKey;
    legacyInlay["ModpackId"] = legacyPack;
    legacyStage["Objects"] = new System.Text.Json.Nodes.JsonObject { ["plaque-" + legacyKey] = legacyGroup };
    legacyStage["EmbeddedModpacks"] = new System.Text.Json.Nodes.JsonObject
        { [legacyPack] = legacyStage["EmbeddedModpacks"]![originalPack]!.DeepClone() };
    var legacyJSON = legacyStage.ToJsonString();
    File.WriteAllText(legacyPath, legacyJSON);
    var roomName = PhysicalPlaque.ExportRoom(folder, roomId, [firstPlaque, secondPlaque], canvasOnly, false);
    var roomPath = Path.Combine(folder, roomName + ".json");
    var roomJSON = File.ReadAllText(roomPath);
    using var roomStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(roomJSON));
    Check(Stagehand.Definitions.StageDefinition.TryParseJSONStream(roomStream, out var roomStage) &&
        roomStage!.Objects.Count == 2 && roomStage.EmbeddedModpacks.Count == 2 &&
        roomStage.Info.VersionString == "1" && roomStage.Info.IntendedTerritoryType == physicalAnchor.Territory,
        "installed Stagehand parses two plaques as one stage");
    var roomWood = roomStage!.Objects.Values.OfType<Stagehand.Definitions.Objects.GroupDefinition>().Single();
    var roomOrnate = roomStage.Objects.Values.OfType<Stagehand.Definitions.Objects.BgObjectDefinition>().Single();
    Check(roomName.Length <= 24 && roomStage.Objects.Keys.All(k => k.Length <= 13) &&
        roomStage.EmbeddedModpacks.Keys.All(k => k.Length <= 13) &&
        roomStage.EmbeddedModpacks.Values.Select(v => v.DisplayName).Distinct().Count() == 2,
        "room export uses compact, unique artwork IDs and labels");
    Check(roomName != legacyRoomName && Math.Abs(roomWood.Position.Y - 4.75f) < .001f &&
        File.ReadAllText(legacyPath) == legacyJSON,
        "legacy stage stays untouched and its saved placement carries to the new export");
    var roomInlay = (Stagehand.Definitions.Objects.BgObjectDefinition)roomWood.Objects["inlay"];
    Check(roomInlay.ModpackId != roomOrnate.ModpackId &&
        ArtFor(roomStage, roomInlay.ModpackId) != ArtFor(roomStage, roomOrnate.ModpackId) &&
        !roomJSON.Contains("\"House\"") && !roomJSON.Contains("\"Room\"") &&
        !roomJSON.Contains(secondPlaque.Id.ToString("N"), StringComparison.OrdinalIgnoreCase),
        "plaques resolve distinct artwork and no raw room or aquarium IDs");

    var editedStage = System.Text.Json.Nodes.JsonNode.Parse(roomJSON)!;
    var editedGroup = editedStage["Objects"]!.AsObject().Single(o => o.Value?["Type"]?.ToString() == "Group").Value!;
    editedGroup["Position"]!["Y"] = 4.25f;
    editedGroup["Scale"]!["X"] = .85f;
    editedGroup["Objects"]!["inlay"]!["Position"]!["Y"] = .12f;
    File.WriteAllText(roomPath, editedStage.ToJsonString());
    Check(PhysicalPlaque.ExportRoom(folder, roomId, [secondPlaque, firstPlaque with { Names = ["Minnow", "Dace"] }], canvasOnly, false)
        == roomName, "re-export keeps the same room stage even when tank order changes");
    using var updatedStream = new MemoryStream(File.ReadAllBytes(roomPath));
    Check(Stagehand.Definitions.StageDefinition.TryParseJSONStream(updatedStream, out var refreshed) &&
        refreshed!.Info.VersionString == "2" && refreshed.Objects.Count == 2, "Stagehand accepts the refreshed room stage");
    var refreshedWood = refreshed!.Objects.Values.OfType<Stagehand.Definitions.Objects.GroupDefinition>().Single();
    var refreshedInlay = (Stagehand.Definitions.Objects.BgObjectDefinition)refreshedWood.Objects["inlay"];
    Check(Math.Abs(refreshedWood.Position.Y - 4.25f) < .001f && Math.Abs(refreshedWood.Scale.X - .85f) < .001f &&
        Math.Abs(refreshedInlay.Position.Y - .12f) < .001f &&
        ArtFor(roomStage, roomInlay.ModpackId) != ArtFor(refreshed, refreshedInlay.ModpackId) &&
        ArtFor(roomStage, roomOrnate.ModpackId) == ArtFor(refreshed, roomOrnate.ModpackId),
        "re-export changes that plaque's artwork while keeping Stagehand placement edits");

    PhysicalPlaque.ExportRoom(folder, roomId, [firstPlaque, secondPlaque], canvasOnly, true);
    var resetJSON = File.ReadAllText(roomPath);
    using var resetStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(resetJSON));
    Check(Stagehand.Definitions.StageDefinition.TryParseJSONStream(resetStream, out var reset) &&
        reset!.Objects.Values.OfType<Stagehand.Definitions.Objects.GroupDefinition>().Single().Position == group.Position,
        "the optional placement reset uses the saved Fishies mount");
    var stageWithExtra = System.Text.Json.Nodes.JsonNode.Parse(resetJSON)!;
    stageWithExtra["Objects"]!["extra"] = stageWithExtra["Objects"]!.AsObject().First().Value!.DeepClone();
    var extraJSON = stageWithExtra.ToJsonString();
    File.WriteAllText(roomPath, extraJSON);
    try
    {
        PhysicalPlaque.ExportRoom(folder, roomId, [firstPlaque, secondPlaque], canvasOnly, false);
        throw new Exception("Unmanaged stage objects were accepted");
    }
    catch (InvalidDataException) { }
    Check(File.ReadAllText(roomPath) == extraJSON && File.Exists(Path.Combine(folder, woodName + ".json")) &&
        !Directory.EnumerateFiles(folder, "*.tmp").Any(), "custom stage objects and older standalone exports are not overwritten");

    static string ArtFor(Stagehand.Definitions.StageDefinition stage, string id) =>
        Convert.ToBase64String(((Stagehand.Definitions.ModResources.EmbeddedModResourceDefinition)
            stage.EmbeddedModpacks[id].ModdedResources[PhysicalPlaque.Paint]).CompressedDataBytes);

    var near = new System.Numerics.Vector3(1, 0, 0);
    Check(anchor.VisibleFrom(1, 123, 7, near), "nearby in the exact room");
    Check(!anchor.VisibleFrom(1, 123, 8, near), "other room never displays");
    Check(!anchor.VisibleFrom(1, 124, 7, near), "other house never displays");
    Check(!anchor.VisibleFrom(2, 123, 7, near), "other territory never displays");
    Check(!anchor.VisibleFrom(1, 123, 7, new(7, 0, 0)), "out of range never displays");
    var saved = JsonSerializer.Deserialize<AquariumAnchor>(JsonSerializer.Serialize(anchor));
    Check(saved == anchor && saved.VisibleFrom(1, 123, 7, near), "saved anchor round-trips");
    var store = new PlaqueStore(path);
    Check(store.Load().Count == 0, "starts empty");
    var first = new FishMemory(Guid.NewGuid(), "Pebblefin", "Fictional Friend", "A gift after our first party. 🐟");
    var second = new FishMemory(Guid.NewGuid(), first.Nickname, "Another Fictional Friend", "Same nickname, different fish.");
    store.Save([first, second]);
    Check(new PlaqueStore(path).Load().SequenceEqual([first, second]), "reload preserves text, Unicode, and independent IDs");
    var edited = first with { Memory = "New memory\nsecond line" };
    store.Save([edited, second]);
    Check(new PlaqueStore(path).Load().SequenceEqual([edited, second]), "editing one entry persists without changing the other");
    var catalog = new AquariumCatalog(folder);
    var file = catalog.FishPath(Guid.Empty);
    var anchorFile = catalog.AnchorPath(Guid.Empty);
    new PlaqueStore(file).Save([first]);
    File.WriteAllText(anchorFile, JsonSerializer.Serialize(anchor));
    var oldFish = File.ReadAllText(file);
    var oldAnchor = File.ReadAllText(anchorFile);
    Check(catalog.Load().SequenceEqual([AquariumCatalog.First]), "old setup opens as Left aquarium without migration");
    File.WriteAllText(Path.Combine(folder,"aquariums.json"),
        JsonSerializer.Serialize(new[] { new { Id = Guid.Empty, Name = "Existing tank" } }));
    Check(!catalog.Load()[0].HideNameOnPlaque, "older aquarium lists show the plaque title by default");
    var additional = Enumerable.Range(2, 64).Select(n => new AquariumInfo(Guid.NewGuid(), $"Aquarium {n}")).ToArray();
    catalog.Save([AquariumCatalog.First, .. additional]);
    Check(new AquariumCatalog(folder).Load().Skip(1).SequenceEqual(additional), "64 additional tanks reload in order");
    var testTank = additional[0];
    var otherTank = additional[1];
    new PlaqueStore(catalog.FishPath(testTank.Id)).Save([second]);
    File.WriteAllText(catalog.AnchorPath(testTank.Id), JsonSerializer.Serialize(anchor with { X = 3 }));
    Check(new PlaqueStore(catalog.FishPath(testTank.Id)).Load().SequenceEqual([second]) &&
        new PlaqueStore(catalog.FishPath(otherTank.Id)).Load().Count == 0 &&
        !File.Exists(catalog.AnchorPath(otherTank.Id)), "new tanks have separate fish lists and positions");
    Check(File.ReadAllText(file) == oldFish && File.ReadAllText(anchorFile) == oldAnchor, "original fish and anchor are preserved byte-for-byte");
    var names = catalog.Load();
    names[1] = testTank with { HideNameOnPlaque = true };
    catalog.Save(names);
    names = catalog.Load();
    Check(names[1].HideNameOnPlaque && !names[2].HideNameOnPlaque && names[1].Name == testTank.Name,
        "plaque title visibility persists per tank without changing the saved name");
    names[1] = names[1] with { Name = "Renamed aquarium" };
    catalog.Save(names);
    Check(catalog.Load()[1] is { Name: "Renamed aquarium", HideNameOnPlaque: true } &&
        new PlaqueStore(catalog.FishPath(testTank.Id)).Load().SequenceEqual([second]) &&
        File.Exists(catalog.AnchorPath(testTank.Id)), "renaming preserves the fish and position");
    File.WriteAllText(path, "{broken");
    try { _ = store.Load(); throw new Exception("Corrupt save was accepted"); }
    catch (JsonException) { Check(File.ReadAllText(path) == "{broken", "corrupt save is rejected and left untouched"); }
}
finally
{
    foreach (var file in Directory.Exists(folder) ? Directory.EnumerateFiles(folder) : []) File.Delete(file);
    if (Directory.Exists(folder)) Directory.Delete(folder);
}
