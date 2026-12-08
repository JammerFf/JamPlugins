using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Globalization;

namespace FishMemories;

internal static class PhysicalPlaque
{
    internal const string Model = "bgcommon/hou/indoor/general/0204/bgparts/fun_b0_m0204.mdl";
    internal const string Paint = "bgcommon/hou/indoor/general/0204/texture/fun_b0_m0204_0b_d.tex";
    private const int Side = 512;
    private const int Mips = 10;
    private const int TexHeader = 80;
    internal const float DefaultExportHeight = .54f;
    internal static PlaqueMount FitExportHeight(PlaqueMount mount) =>
        mount with { Height = Math.Max(mount.Height, DefaultExportHeight) };

    private const float ModelWidth = 1.5622971f, ModelHeight = 3.122631f;
    private const float ModelCenterY = .12146075f, ModelCenterZ = .04875623f;

    internal static string[] Names(IEnumerable<string> names)
    {
        var visible = names.Select(Clean).Where(n => n.Length != 0).ToArray();
        return visible.Length <= 4 ? visible :
            [..visible.Take(4), $"+ {visible.Length - 4} more"];
    }

    internal static string Clean(string value)
    {
        var singleLine = string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return string.Concat(singleLine.EnumerateRunes().Where(r => !Rune.IsControl(r)).Take(65)
            .Select(r => r.ToString()));
    }

    internal static string GetStageFolder(string configFile)
    {
        if (!File.Exists(configFile))
            throw new IOException("Open Stagehand once so it can set up its stage library.");
        using var config = JsonDocument.Parse(File.ReadAllText(configFile));
        if (config.RootElement.ValueKind != JsonValueKind.Object ||
            !config.RootElement.TryGetProperty("DefinitionLibraryPath", out var path) ||
            path.ValueKind != JsonValueKind.String || path.GetString() is not { } directory ||
            !Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
            throw new IOException("Stagehand's stage folder was not found. Check its library path.");
        return Path.GetFullPath(directory);
    }

    internal static string Export(string folder, AquariumAnchor anchor, string title, string[] names, PlaqueFrame frame = PlaqueFrame.Ornate, byte[]? canvasModel = null)
    {
        var stageName = $"Fishies Plaque - {Guid.NewGuid():N}"[..29];
        WriteStage(Path.Combine(folder, stageName + ".json"),
            Build(stageName, anchor, title, names, frame, canvasModel), overwrite: false);
        return stageName;
    }

    private static void WriteStage(string destination, byte[] bytes, bool overwrite)
    {
        var temp = destination + $".{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, destination, overwrite);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    internal sealed record RoomPlaque(Guid Id, AquariumAnchor Anchor, string Title, string[] Names, PlaqueFrame Frame);

    internal static string ExportRoom(string folder, Guid stageId, IReadOnlyList<RoomPlaque> plaques,
        byte[]? canvasModel, bool useFishiesPlacement)
    {
        if (stageId == Guid.Empty || plaques.Count == 0)
            throw new ArgumentException("Save at least one named, mounted plaque in this room.");
        var first = plaques[0].Anchor;
        if (plaques.Any(p => !p.Anchor.MatchesRoom(first.Territory, first.House, first.Room)) ||
            plaques.Select(p => p.Id).Distinct().Count() != plaques.Count)
            throw new ArgumentException("Plaques must be distinct and belong to the same room.");

        // Match the compact metadata of the room export accepted by PlayerSync.
        var stageName = $"Fishies {stageId:N}"[..24];
        var destination = Path.Combine(folder, stageName + ".json");
        var legacyName = $"Fishies Room - {stageId:N}";
        var legacyPath = Path.Combine(folder, legacyName + ".json");
        var updating = File.Exists(destination);
        var previousPath = updating ? destination : legacyPath;
        var objectPrefix = updating ? "p" : "plaque-";
        var packPrefix = updating ? "a" : "fishies-art-";
        var keyLength = updating ? 12 : 32;
        JsonObject? oldObjects = null;
        var version = 1;
        if (File.Exists(previousPath))
        {
            using var previous = File.OpenRead(previousPath);
            var prior = JsonNode.Parse(previous) as JsonObject;
            if (prior?["FormatVersion"]?.ToString() != "2" || prior["Info"] is not JsonObject info ||
                info["Name"]?.ToString() != (updating ? stageName : legacyName) ||
                info["IntendedTerritoryType"]?.ToString() != first.Territory.ToString(CultureInfo.InvariantCulture) ||
                prior["Objects"] is not JsonObject existing ||
                prior["EmbeddedModpacks"] is not JsonObject existingPacks ||
                existing.Any(p => !IsManagedKey(p.Key, objectPrefix, keyLength) || !HasManagedShape(p.Value)) ||
                existingPacks.Any(p => !IsManagedKey(p.Key, packPrefix, keyLength)))
                throw new InvalidDataException("This stage has been renamed or has extra objects. Fishies left it untouched.");
            if (updating)
            {
                if (!int.TryParse(info["VersionString"]?.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var savedVersion) ||
                    savedVersion < 1 || savedVersion == int.MaxValue)
                    throw new InvalidDataException("This stage has a custom version. Fishies left it untouched.");
                version = savedVersion + 1;
            }
            oldObjects = existing;
        }

        var objects = new Dictionary<string, object>();
        var artwork = new Dictionary<string, object>();
        foreach (var plaque in plaques)
        {
            var id = ExportKey($"{stageId:N}/{plaque.Id:N}");
            var objectId = "p" + id[..12];
            var packId = "a" + id[..12];
            var artworkLabel = "Plaque artwork " + (artwork.Count + 1).ToString(CultureInfo.InvariantCulture);
            var (model, pack) = BuildParts(plaque.Anchor, plaque.Title, plaque.Names, plaque.Frame,
                canvasModel, packId, artworkLabel);
            var node = JsonSerializer.SerializeToNode(model)!.AsObject();
            var previousId = updating ? objectId : "plaque-" + id;
            if (!useFishiesPlacement && oldObjects?[previousId] is JsonObject previous)
                PreservePlacement(node, previous);
            objects.Add(objectId, node);
            artwork.Add(packId, pack);
        }
        WriteStage(destination, SerializeStage(stageName, first.Territory, version, objects, artwork),
            overwrite: updating);
        return stageName;
    }

    private static bool HasManagedShape(JsonNode? node)
    {
        if (node is not JsonObject obj) return false;
        return obj["Type"]?.ToString() switch
        {
            "BgObject" => obj["ModelGamePath"]?.ToString() == Model && obj["Objects"] is null,
            "Group" => obj["Objects"] is JsonObject children && children.Count == 2 &&
                children["frame"] is JsonObject frame && frame["Type"]?.ToString() == "BgObject" &&
                frame["ModelGamePath"]?.ToString() == WoodenInlay.FrameModel && frame["Objects"] is null &&
                children["inlay"] is JsonObject inlay && inlay["Type"]?.ToString() == "BgObject" &&
                inlay["ModelGamePath"]?.ToString() == Model && inlay["Objects"] is null,
            _ => false
        };
    }

    private static bool IsManagedKey(string key, string prefix, int keyLength) =>
        key.StartsWith(prefix, StringComparison.Ordinal) && key.Length == prefix.Length + keyLength &&
        key.AsSpan(prefix.Length).IndexOfAnyExcept("0123456789ABCDEF") < 0;

    private static string ExportKey(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, 16));

    private static void PreservePlacement(JsonObject next, JsonObject previous)
    {
        if (next["Type"]?.ToString() != previous["Type"]?.ToString() ||
            next["ModelGamePath"]?.ToString() != previous["ModelGamePath"]?.ToString())
            return;
        foreach (var name in new[] { "Position", "RotationPitchYawRollDegrees", "Scale" })
        {
            if (previous[name] is JsonObject v &&
                new[] { "X", "Y", "Z" }.All(axis => v[axis] is JsonValue n &&
                    n.TryGetValue<float>(out var value) && float.IsFinite(value)))
                next[name] = v.DeepClone();
        }
        if (next["Objects"] is JsonObject children && previous["Objects"] is JsonObject oldChildren)
            foreach (var (key, child) in children)
                if (child is JsonObject currentChild && oldChildren[key] is JsonObject oldChild)
                    PreservePlacement(currentChild, oldChild);
    }

    internal static byte[] Build(string stageName, AquariumAnchor anchor, string title, string[] names, PlaqueFrame frame = PlaqueFrame.Ornate, byte[]? canvasModel = null)
    {
        var packId = "a" + ExportKey(stageName)[..12];
        var (plaque, pack) = BuildParts(anchor, title, names, frame, canvasModel, packId);
        return SerializeStage(stageName, anchor.Territory, 1, new() { ["plaque"] = plaque }, new() { [packId] = pack });
    }

    private static (object Plaque, object Pack) BuildParts(AquariumAnchor anchor, string title, string[] names,
        PlaqueFrame frame, byte[]? canvasModel, string pack, string artworkLabel = "Plaque artwork")
    {
        if (!anchor.IsValid() || anchor.Mount is not { } mount)
            throw new ArgumentException("Save a mounted plaque first.", nameof(anchor));
        if (names.Length is < 1 or > 5)
            throw new ArgumentException("Add at least one named fish first.", nameof(names));
        mount = FitExportHeight(mount);
        var center = mount.Center();
        var normal = Vector3.Normalize(new Vector3(-mount.RightZ, 0, mount.RightX));
        // Align the stock portrait's +Z face with the selected surface normal.
        var yaw = MathF.Atan2(normal.X, normal.Z) * (180 / MathF.PI);
        var scale = new Vector3(mount.Width / ModelWidth, mount.Height / ModelHeight, .25f);
        var position = center + normal * (.026f - ModelCenterZ * scale.Z)
            - Vector3.UnitY * ModelCenterY * scale.Y;
        var pixels = Draw(title, names, anchor.BrightnessPercent);
        var resources = new Dictionary<string, object> { [Paint] = Embed(EncodeTex(pixels)) };
        var rotation = new Vector3(0, yaw, 0);
        object plaque = Background("Ornate plaque", Model, position, rotation, scale, pack);
        if (frame == PlaqueFrame.Wooden)
        {
            if (canvasModel is null || canvasModel.Length == 0)
                throw new InvalidDataException("The wooden frame needs the inlay model from the installed game.");
            resources[Model] = Embed(canvasModel);
            var frameScale = new Vector3(mount.Width / WoodenInlay.FrameWidth, mount.Height / WoodenInlay.FrameHeight, .42f);
            var inlayScale = new Vector3(frameScale.X * (.437f / .60f), frameScale.Y * (.142f / .52f), .25f);
            // The original wooden frame and the text surface are children of one
            // stage group so they can be positioned and resized together.
            plaque = new {
                Type = "Group", DisplayName = "Wooden plaque (resize this group)", IsDisabled = false,
                Position = XYZ(center + normal * .018f), RotationPitchYawRollDegrees = XYZ(rotation),
                Scale = XYZ(Vector3.One), ModpackId = "",
                Objects = new Dictionary<string, object> {
                    ["frame"] = Background("Wooden border", WoodenInlay.FrameModel, Vector3.Zero, Vector3.Zero, frameScale, ""),
                    ["inlay"] = Background("Artwork inlay", Model,
                        new Vector3(0, -.04565f * inlayScale.Y, .014f), Vector3.Zero, inlayScale, pack)
                }
            };
        }
        else if (frame != PlaqueFrame.Ornate) throw new ArgumentOutOfRangeException(nameof(frame));

        return (plaque, new { DisplayName = artworkLabel, ModdedResources = resources });
    }

    private static byte[] SerializeStage(string stageName, uint territory, int version,
        Dictionary<string, object> objects, Dictionary<string, object> packs)
    {
        var stage = new
        {
            FormatVersion = 2,
            Info = new { Name = stageName, AuthorName = "Fishies",
                VersionString = version.ToString(CultureInfo.InvariantCulture),
                Description = "Aquarium plaques exported from Fishies.", IntendedTerritoryType = territory },
            Objects = objects,
            EmbeddedModpacks = packs
        };
        return JsonSerializer.SerializeToUtf8Bytes(stage, new JsonSerializerOptions { WriteIndented = true });
    }

    private static object Background(string name, string model, Vector3 position, Vector3 rotation, Vector3 scale, string pack) =>
        new { Type = "BgObject", DisplayName = name, IsDisabled = false, Position = XYZ(position),
            RotationPitchYawRollDegrees = XYZ(rotation), Scale = XYZ(scale),
            ModelGamePath = model, ModpackId = pack, Opacity = 1 };

    private static object Embed(byte[] bytes)
    {
        using var compressed = new MemoryStream();
        using (var zip = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen:true)) zip.Write(bytes);
        return new Dictionary<string, object> {
            ["$type"] = "Embedded", ["CompressionScheme"] = "Zlib", ["CompressedDataBytes"] = compressed.ToArray()
        };
    }


    private static object XYZ(Vector3 v) => new { v.X, v.Y, v.Z };

    internal static byte[] EncodeTex(byte[] pixels)
    {
        if (pixels.Length != Side * Side * 4) throw new ArgumentException("Invalid BGRA size.", nameof(pixels));
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        writer.Write(0x00800000u); // 2D
        writer.Write(0x1450u); // A8R8G8B8 (BGRA bytes)
        writer.Write((ushort)Side); writer.Write((ushort)Side); writer.Write((ushort)1);
        writer.Write((byte)Mips); writer.Write((byte)0);
        writer.Write(0u); writer.Write(1u); writer.Write(2u);
        while (data.Length < TexHeader) writer.Write(0u);
        var level = pixels;
        for (int i = 0, side = Side; i < Mips; i++, side /= 2)
        {
            var nextOffset = data.Length;
            data.Position = 28 + i * 4;
            writer.Write((uint)nextOffset);
            data.Position = nextOffset;
            writer.Write(level);
            if (i == Mips - 1) break;
            var half = side / 2;
            var next = new byte[half * half * 4];
            for (int y = 0; y < half; y++)
            for (int x = 0; x < half; x++)
            {
                var j = (2 * y * side + 2 * x) * 4;
                for (int c = 0; c < 4; c++)
                    next[(y * half + x) * 4 + c] = (byte)((level[j+c] + level[j+4+c] +
                        level[j+side*4+c] + level[j+side*4+4+c] + 2) / 4);
            }
            level = next;
        }
        return data.ToArray();
    }

    private static byte[] Draw(string title, string[] names, int brightness)
    {
        var dc = CreateCompatibleDC(0);
        if (dc == 0) throw new InvalidOperationException("Could not start the plaque renderer.");
        nint bitmap = 0, oldBitmap = 0;
        try
        {
            var info = new BitmapInfo { Size = 40, Width = Side, Height = -Side, Planes = 1, BitCount = 32 };
            bitmap = CreateDIBSection(dc, ref info, 0, out var bits, 0, 0);
            if (bitmap == 0 || bits == 0) throw new InvalidOperationException("Could not create plaque artwork.");
            oldBitmap = SelectObject(dc, bitmap);
            if (oldBitmap == 0 || oldBitmap == -1) throw new InvalidOperationException("Could not select plaque artwork.");
            var bg = Rgb(28,45,54,brightness);
            var gold = Rgb(255,215,145,brightness);
            var ivory = Rgb(255,251,232,brightness);
            Fill(dc, new(0,0,Side,Side), bg);
            Fill(dc, new(22,22,Side-22,Side-22), gold);
            Fill(dc, new(28,28,Side-28,Side-28), bg);
            SetBkMode(dc, 1);
            var heading = Clean(title);
            var top = 159;
            var height = 265 / names.Length;
            if (heading.Length > 0)
            {
                Text(dc, heading, new(44,55,468,133), 48, gold);
                Fill(dc, new(92,144,420,148), gold);
            }
            else
            {
                height = Math.Min(96, 392 / names.Length);
                top = (Side - height * names.Length) / 2;
            }
            for (var i = 0; i < names.Length; i++)
            {
                var y = top + i * height;
                Text(dc, names[i], new(43,y,469,y+height), Math.Min(75,height-6), ivory);
            }
            GdiFlush();
            var pixels = new byte[Side * Side * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            return pixels;
        }
        finally
        {
            if (oldBitmap != 0 && oldBitmap != -1) SelectObject(dc,oldBitmap);
            if (bitmap != 0) DeleteObject(bitmap);
            DeleteDC(dc);
        }
    }

    private static uint Rgb(int r, int g, int b, int brightness) =>
        (uint)(r * brightness / 100 | (g * brightness / 100 << 8) | (b * brightness / 100 << 16));

    private static void Fill(nint dc, Rect rect, uint color)
    {
        var brush = CreateSolidBrush(color);
        if (brush == 0) throw new InvalidOperationException("Could not create plaque fill.");
        try { if (FillRect(dc, ref rect, brush) == 0) throw new InvalidOperationException("Could not draw plaque fill."); }
        finally { DeleteObject(brush); }
    }

    private static void Text(nint dc, string label, Rect rect, int size, uint color)
    {
        SetTextColor(dc, color);
        const uint centered = 0x1 | 0x4 | 0x20 | 0x800 | 0x8000;
        for (; size >= 16; size -= 2)
        {
            var font = CreateFontW(-size,0,0,0,700,0,0,0,1,0,0,4,0,"Segoe UI");
            if (font == 0) throw new InvalidOperationException("Could not create plaque font.");
            var prior = SelectObject(dc,font);
            if (prior == 0 || prior == -1)
            {
                DeleteObject(font);
                throw new InvalidOperationException("Could not select plaque font.");
            }
            try
            {
                if (!GetTextExtentPoint32W(dc,label,label.Length,out var measured))
                    throw new InvalidOperationException("Could not measure plaque text.");
                if (measured.Width <= rect.Right - rect.Left || size == 16 || size == 17)
                {
                    if (DrawTextW(dc,label,label.Length,ref rect,centered) == 0)
                        throw new InvalidOperationException("Could not draw plaque text.");
                    return;
                }
            }
            finally { SelectObject(dc,prior); DeleteObject(font); }
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo
    {
        public uint Size;
        public int Width,Height;
        public ushort Planes,BitCount;
        public uint Compression,ImageSize;
        public int Xppm,Yppm;
        public uint ColorsUsed,Important;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Rect(int left,int top,int right,int bottom)
    {
        public int Left=left, Top=top, Right=right, Bottom=bottom;
    }

    [StructLayout(LayoutKind.Sequential)] private struct TextSize { public int Width,Height; }

    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc,ref BitmapInfo info,uint usage,out nint bits,nint section,uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc,nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern int SetBkMode(nint dc,int mode);
    [DllImport("gdi32.dll")] private static extern uint SetTextColor(nint dc,uint color);
    [DllImport("gdi32.dll")] private static extern nint CreateSolidBrush(uint color);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("gdi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern nint CreateFontW(int height,int width,int escapement,int orientation,int weight,uint italic,uint underline,uint strike,uint charset,uint outPrecision,uint clipPrecision,uint quality,uint pitch,string face);
    [DllImport("gdi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern bool GetTextExtentPoint32W(nint dc,string text,int count,out TextSize size);
    [DllImport("user32.dll")] private static extern int FillRect(nint dc,ref Rect rect,nint brush);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern int DrawTextW(nint dc,string text,int count,ref Rect rect,uint flags);
}
