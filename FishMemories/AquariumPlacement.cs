using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;

using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace FishMemories;

internal sealed class AquariumPlacement
{
    private readonly string path;
    private readonly IGameGui gui;
    private readonly IObjectTable objects;
    private readonly IClientState client;
    private readonly ICondition condition;
    private readonly IPluginLog log;

    private AquariumAnchor? hovered;
    private Vector2 hoverStart;
    private double hoverSince;
    private double nextProbe;
    private AquariumAnchor? anchor;
    private AquariumAnchor? draft;
    private RoomKey? placementRoom;
    private bool canWrite = true;
    private string status = "";
    internal readonly record struct RoomKey(uint Territory, ulong House, short Room);

    public AquariumPlacement(string path, IGameGui gui, IObjectTable objects, IClientState client, ICondition condition, IPluginLog log)
    {
        this.path = path;
        this.gui = gui;
        this.objects = objects;
        this.client = client;
        this.condition = condition;
        this.log = log;

        try
        {
            if (File.Exists(path))
            {
                anchor = JsonSerializer.Deserialize<AquariumAnchor>(File.ReadAllText(path));
                if (anchor is null || !anchor.IsValid()) throw new JsonException("Invalid aquarium position.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            anchor = null;
            canWrite = false;
            status = "Could not read the plaque position. Its save file was left untouched.";
            log.Error(ex, "Could not load the aquarium position.");
        }
    }

    internal AquariumAnchor? SavedAnchor => anchor;
    internal bool IsPlacing => placementRoom is not null;

    private RoomKey? CurrentRoom() => CurrentRoom(objects, client, condition);

    internal static unsafe RoomKey? CurrentRoom(IObjectTable objects, IClientState client, ICondition condition)
    {
        if (!client.IsLoggedIn || objects.LocalPlayer is null ||
            condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51])
            return null;
        var housing = HousingManager.Instance();
        if (housing == null || housing->IndoorTerritory == null || !housing->IsInside())
            return null;
        var room = housing->GetCurrentRoom();
        var house = housing->GetCurrentIndoorHouseId().Id;
        if (house == 0 || room is <= 0 or >= 1023 || client.TerritoryType == 0) return null;
        return new(client.TerritoryType, house, room);
    }

    public void DrawControls()
    {
        if (canWrite)
        {
            if (placementRoom is not null)
            {
                ImGui.TextWrapped(draft is null
                    ? "Aim at a flat panel under the glass. Hold still until Ready, then click Use preview."
                    : "Check the placement from another angle before saving. Use preview can pick a different spot.");
                if (hovered is { } ready && ImGui.Button("Use preview"))
                    draft = ready with { BrightnessPercent = draft?.BrightnessPercent ?? ready.BrightnessPercent };
                if (draft is { Mount: { } mount } current)
                {
                    var vertical = mount.VerticalOffset;
                    var changeVertical = ImGui.SliderFloat("Up / down", ref vertical, -PlaqueMount.MaxVerticalOffset,
                        PlaqueMount.MaxVerticalOffset, "%.2f");
                    var horizontal = mount.HorizontalOffset;
                    var changeHorizontal = ImGui.SliderFloat("Left / right", ref horizontal, -PlaqueMount.MaxHorizontalOffset,
                        PlaqueMount.MaxHorizontalOffset, "%.2f");
                    var depth = mount.DepthOffset;
                    var changeDepth = ImGui.SliderFloat("In / out", ref depth, -PlaqueMount.MaxDepthOffset,
                        PlaqueMount.MaxDepthOffset, "%.2f");
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip("Negative moves into the wall. Positive moves away from it.");
                    if (changeVertical || changeHorizontal || changeDepth)
                        draft = current with { Mount = mount with { VerticalOffset = vertical, HorizontalOffset = horizontal, DepthOffset = depth } };
                }
                if (draft is { } styled)
                {
                    var brightness = styled.BrightnessPercent;
                    if (ImGui.SliderInt("Artwork brightness", ref brightness, AquariumAnchor.MinBrightness,
                        AquariumAnchor.DefaultBrightness, "%d%%"))
                        draft = styled with { BrightnessPercent = brightness };
                }
                if (draft is { } proposed && ImGui.Button("Save plaque position")) Save(proposed);
                if (draft is not null) ImGui.SameLine();
                if (ImGui.Button("Cancel placement")) Cancel();
            }
            else
            {
                if (ImGui.Button(anchor?.Mount is null ? "Mount on surface" : "Move mounted plaque"))
                    StartPlacement();
                ImGui.TextWrapped("Resize and reposition the exported plaque in Stagehand. This is just a preview for initial placement");
            }
        }
        if (status.Length > 0) ImGui.TextWrapped(status);
    }

    private void StartPlacement()
    {
        Cancel();
        placementRoom = CurrentRoom();
        if (anchor is { Mount: not null } existing &&
            placementRoom == new RoomKey(existing.Territory, existing.House, existing.Room))
            draft = existing;
        status = placementRoom is null ? "Enter your FC private room before placing the plaque." : "";
    }

    public void Cancel()
    {
        placementRoom = null;
        hovered = null;
        hoverSince = 0;
        nextProbe = 0;
        draft = null;
    }

    public void DrawOverlay(string? aquariumName, string[] preview, RoomKey? room, Vector3? playerPosition)
    {
        if (placementRoom is null) return;
        if (placementRoom != room)
        {
            Cancel();
            status = "Placement canceled because you left the room.";
            return;
        }
        if (room is not { } key || playerPosition is not { } position) return;
        if (ImGui.IsKeyPressed(ImGuiKey.Escape)) { Cancel(); return; }

        var viewport = ImGui.GetMainViewport();
        var cursor = ImGui.GetMousePos();
        var now = ImGui.GetTime();
        var onUi = ImGui.GetIO().WantCaptureMouse;
        if (!onUi)
        {
            if (hoverSince == 0 || Vector2.DistanceSquared(cursor, hoverStart) > 16)
            {
                hoverStart = cursor;
                hoverSince = now;
            }
            if (now - hoverSince >= .65 && now >= nextProbe)
            {
                nextProbe = now + .15;
                if (TryPick(cursor - viewport.Pos, position, key) is { } candidate)
                    hovered = candidate;
            }
        }
        else hoverSince = 0;

        if (draft is { Mount: { } mountedDraft } previewAnchor)
            DrawMounted(PhysicalPlaque.FitExportHeight(mountedDraft), viewport.Pos, aquariumName is null ? preview : [aquariumName + " (placement guide)", .. preview], previewAnchor.BrightnessPercent);
        else if (hovered is { Mount: { } mountedHover } hoverAnchor)
        {
            DrawMounted(PhysicalPlaque.FitExportHeight(mountedHover), viewport.Pos, aquariumName is null ? preview : [aquariumName, .. preview], hoverAnchor.BrightnessPercent);
            Label(mountedHover.Center() + Vector3.UnitY * (PhysicalPlaque.FitExportHeight(mountedHover).Height * .65f), viewport.Pos, ["Ready: use preview"]);
        }
        else if (!onUi && gui.ScreenToWorld(cursor - viewport.Pos, out var hit, 30f) &&
            Vector3.DistanceSquared(position, hit) <= AquariumAnchor.ViewDistance * AquariumAnchor.ViewDistance)
            Label(hit, viewport.Pos, ["Hold over a flat, solid panel"]);
    }

    private AquariumAnchor? TryPick(Vector2 cursor, Vector3 player, RoomKey room)
    {
        if (!gui.ScreenToWorld(cursor, out var hit, 30f) ||
            Vector3.DistanceSquared(player, hit) > AquariumAnchor.ViewDistance * AquariumAnchor.ViewDistance)
            return null;

        var point = hit + Vector3.UnitY * .08f;
        var fallback = new AquariumAnchor(room.Territory, room.House, room.Room, point.X, point.Y, point.Z)
        {
            BrightnessPercent = anchor?.BrightnessPercent ?? AquariumAnchor.DefaultBrightness,
        };

        // Sample an area instead of guessing the aquarium's rotation from the player's facing.
        var dx = Vector2.UnitX * 14;
        var dy = Vector2.UnitY * 7;
        if (!gui.ScreenToWorld(cursor - dx, out var left, 30f) ||
            !gui.ScreenToWorld(cursor + dx, out var right, 30f) ||
            !gui.ScreenToWorld(cursor - dy, out var top, 30f) ||
            !gui.ScreenToWorld(cursor + dy, out var bottom, 30f) ||
            !PlaqueMount.TryFit(hit, left, right, top, bottom, out var surface) || surface is null)
            return null;
        if (anchor is { } old && old.Territory == room.Territory && old.House == room.House && old.Room == room.Room)
        {
            fallback = old;
            if (old.Mount is { } previous)
                surface = surface with { Width = previous.Width, Height = previous.Height };
        }
        return fallback with { Mount = surface };
    }

    private unsafe void DrawMounted(PlaqueMount mount, Vector2 viewportOrigin, string[] lines, int brightness)
    {
        Span<Vector3> corners = stackalloc Vector3[4];
        Span<Vector2> projected = stackalloc Vector2[4];
        mount.Corners(corners);
        for (var i = 0; i < 4; i++)
        {
            if (!gui.WorldToScreen(corners[i], out var screen, out _)) return;
            projected[i] = screen + viewportOrigin;
        }
        if (!PlaqueProjection.TryCreate(projected, out var transform)) return;
        var draw = ImGui.GetBackgroundDrawList();
        var textSize = lines.Select(line => ImGui.CalcTextSize(line)).ToArray();
        var size = new Vector2(MathF.Max(96, textSize.Max(x => x.X) + 22), textSize.Sum(x => MathF.Ceiling(x.Y) + 3) + 13);
        var origin = PlaqueLayout.Snap(viewportOrigin) + new Vector2(16, 16);

        // Add only our own vertices, then map them from plaque coordinates onto the world plane.
        var first = draw.VtxBuffer.Size;
        draw.PushClipRectFullScreen();
        try { DrawArtwork(draw, origin, size, lines, textSize, mounted: true, brightness: brightness); }
        finally { draw.PopClipRect(); }
        var vertices = draw.VtxBuffer;
        for (var i = first; i < vertices.Size; i++)
        {
            ref var vertex = ref vertices.Data[i];
            var uv = (vertex.Pos - origin) / size;
            vertex.Pos = transform.Map(Math.Clamp(uv.X, 0, 1), Math.Clamp(uv.Y, 0, 1));
        }
    }

    private void Label(Vector3 position, Vector2 viewportOrigin, string[] lines)
    {
        if (!gui.WorldToScreen(position, out var screen) || !float.IsFinite(screen.X) || !float.IsFinite(screen.Y))
            return;
        var at = PlaqueLayout.Snap(screen + viewportOrigin);

        // Round the plaque and all text offsets together, so no line independently jumps a pixel.
        var textSize = lines.Select(line => ImGui.CalcTextSize(line)).ToArray();
        var size = new Vector2(2 * MathF.Ceiling(textSize.Max(x => x.X) / 2) + 22,
            textSize.Sum(x => MathF.Ceiling(x.Y) + 3) + 13);
        var min = at - new Vector2(size.X * .5f, size.Y);
        DrawArtwork(ImGui.GetForegroundDrawList(), min, size, lines, textSize);
    }

    private static void DrawArtwork(ImDrawListPtr draw, Vector2 min, Vector2 size, string[] lines, Vector2[] textSize, bool mounted = false, int brightness = AquariumAnchor.DefaultBrightness)
    {
        var max = min + size;
        var centerX = min.X + size.X * .5f;
        if (mounted)
        {
            // A solid frame holds up better than a hairline stroke after perspective scaling.
            var inset = new Vector2(3.5f);
            draw.AddRectFilled(min, max, PlaqueLayout.DimColor(0xffb39262, brightness), 6);
            draw.AddRectFilled(min + inset, max - inset, PlaqueLayout.DimColor(0xff2c211a, brightness), 3);
        }
        else
        {
            draw.AddRectFilled(min, max, PlaqueLayout.DimColor(0xf02c211a, brightness), 6);
            draw.AddRect(min, max, PlaqueLayout.DimColor(0xffb39262, brightness), 6);
        }
        var y = min.Y + 7;
        for (var i = 0; i < lines.Length; i++)
        {
            draw.AddText(new Vector2(PlaqueLayout.CenteredLineX(centerX, textSize[i].X), y),
                PlaqueLayout.DimColor(i == 0 ? 0xffd5e8ff : 0xfffff4e3, brightness), lines[i]);
            y += MathF.Ceiling(textSize[i].Y) + 3;
        }
    }

    private void Save(AquariumAnchor next)
    {
        if (!next.IsValid() || CurrentRoom() != new RoomKey(next.Territory, next.House, next.Room)) return;
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temp, JsonSerializer.Serialize(next, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, path, overwrite: true);
            anchor = next;
            status = "";
            Cancel();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            status = "Could not save this position. The previous position is unchanged.";
            log.Error(ex, "Could not save the aquarium position.");
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { log.Error(ex, "Could not remove a temporary aquarium position file."); }
        }
    }
}
