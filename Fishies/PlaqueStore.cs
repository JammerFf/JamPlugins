using System.Text.Json;

namespace FishMemories;

internal sealed record FishMemory(Guid Id, string Nickname, string Giver, string Memory);

internal sealed class PlaqueStore(string path)
{
    public List<FishMemory> Load()
    {
        if (!File.Exists(path)) return [];
        using var stream = File.OpenRead(path);
        var entries = JsonSerializer.Deserialize<List<FishMemory>>(stream);
        if (entries is null || entries.Any(e => e is null || e.Id == Guid.Empty ||
            e.Nickname is null || e.Giver is null || e.Memory is null) ||
            entries.Select(e => e.Id).Distinct().Count() != entries.Count)
            throw new JsonException("Invalid Fish Memories save file.");
        return entries;
    }

    public void Save(List<FishMemory> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, entries, new JsonSerializerOptions { WriteIndented = true });
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
