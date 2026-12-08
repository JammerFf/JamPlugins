using System.Text.Json;

namespace FishMemories;

internal sealed record AquariumInfo(Guid Id, string Name)
{
    public bool HideNameOnPlaque { get; init; }
    public PlaqueFrame Frame { get; init; } = PlaqueFrame.Wooden;
}

internal sealed class AquariumCatalog(string folder)
{
    internal static readonly AquariumInfo First = new(Guid.Empty, "Left aquarium");
    private string PathToCatalog => Path.Combine(folder, "aquariums.json");

    public List<AquariumInfo> Load()
    {
        if (!File.Exists(PathToCatalog)) return [First];
        var entries = JsonSerializer.Deserialize<List<AquariumInfo>>(File.ReadAllText(PathToCatalog));
        if (entries is null || entries.Any(x => x is null || string.IsNullOrWhiteSpace(x.Name) || !Enum.IsDefined(x.Frame)) ||
            entries.Count(x => x.Id == Guid.Empty) != 1 ||
            entries.Select(x => x.Id).Distinct().Count() != entries.Count)
            throw new JsonException("Invalid aquarium list.");
        return entries;
    }

    public void Save(List<AquariumInfo> entries)
    {
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".aquariums.tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, entries, new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, PathToCatalog, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    // The housing IDs stay in this local config; the stage name is random.
    public Guid GetOrCreateRoomStageId(uint territory, ulong house, short room)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"room-stage-{territory}-{house:X16}-{room}.id");
        if (File.Exists(path))
        {
            if (Guid.TryParseExact(File.ReadAllText(path), "N", out var previous) && previous != Guid.Empty)
                return previous;
            throw new InvalidDataException("This room's Fishies stage ID is invalid.");
        }

        var id = Guid.NewGuid();
        var temp = path + "." + id.ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, id.ToString("N"));
            File.Move(temp, path, overwrite: false);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return id;
    }

    public string FishPath(Guid id) => Path.Combine(folder,
        id == Guid.Empty ? "fish-memories.json" : $"tank-{id:N}.fish.json");

    public string AnchorPath(Guid id) => Path.Combine(folder,
        id == Guid.Empty ? "left-aquarium.json" : $"tank-{id:N}.anchor.json");
}
