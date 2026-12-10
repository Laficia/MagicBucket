using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;

namespace SrankFlag;

public sealed partial class Plugin
{
    private sealed record ClassicMapMarker(SpawnMapPoint Point, Vector2 Uv, string Label, string Tooltip);

    private HuntPointMapBoard? classicMapBoard;
    private bool revealClassicPointMap;
    private SpawnLocation? classicMapLocation;
    private ClassicMapMarker[] classicMapMarkers = [];
    private int classicMapSelection = -1;
    private ISharedImmediateTexture? classicMapTexture;
    private string? classicMapPath;
    private string? classicRefreshMessage;

    private void ResetClassicHuntPointMap()
    {
        classicMapBoard = null;
        classicMapLocation = null;
        classicMapMarkers = [];
        classicMapSelection = -1;
        classicMapTexture = null;
        classicMapPath = null;
        classicRefreshMessage = null;
    }

    private void PrepareClassicMap(HuntPointMapBoard board)
    {
        var previous = classicMapBoard;
        bool sameLocation = classicMapLocation == shownPointLocation && previous?.Texture == board.Texture;
        if (sameLocation && ReferenceEquals(board, previous)) return;
        classicMapBoard = board;
        classicRefreshMessage = board.RefreshMessage;
        classicMapLocation = shownPointLocation;
        if (sameLocation && previous != null && previous.Points.SequenceEqual(board.Points)) return;

        var selected = sameLocation && classicMapSelection >= 0 ? classicMapMarkers[classicMapSelection].Point : null;
        classicMapSelection = -1;
        var markers = new List<ClassicMapMarker>(board.Points.Count);
        if (board.Texture is { } map && classicMapLocation is { } location)
        {
            foreach (var point in board.Points.OrderBy(p => p.Id))
            {
                if (point.Territory != map.Territory || point.World != location.World || point.Instance != location.Instance ||
                    !HuntPointProjection.TryProject(point.X, point.Y, map.SizeFactor, out var uv)) continue;
                if (point.Id == selected?.Id && point.X == selected.X && point.Y == selected.Y)
                    classicMapSelection = markers.Count;
                string label = $"触发点#{point.Id}  ({point.X:0.00}, {point.Y:0.00})";
                markers.Add(new(point, uv, label, $"{label} · {point.Status} · 点击插旗"));
            }
        }
        classicMapMarkers = markers.ToArray();
        if (classicMapPath == board.Texture?.Path) return;
        classicMapPath = board.Texture?.Path;
        classicMapTexture = null;
        if (classicMapPath == null) return;
        try { classicMapTexture = huntMapTextureProvider.GetFromGame(classicMapPath); }
        catch (Exception error) { log.Warning(error, "无法读取狩猎地图 {Path}", classicMapPath); }
    }

    private void DrawClassicHuntPointMap()
    {
        if (!huntPointMapOpen) return;
        if (revealClassicPointMap)
        {
            ImGui.SetNextWindowCollapsed(false);
            ImGui.SetNextWindowFocus();
            revealClassicPointMap = false;
        }
        SetNextClassicSize("map", new Vector2(710, 540));
        ImGui.SetNextWindowSizeConstraints(new Vector2(320, 310), new Vector2(float.MaxValue));
        bool open = true;
        bool expanded = ImGui.Begin("魔法水桶 · S 怪点位图###MagicBucketClassicHuntMap", ref open);
        try
        {
            if (!expanded || !open) return;
            if (ImGui.SmallButton("获取最新排点")) RequestShownHuntMapPoints();
            if (NextClassicMapButton("雀巢排点")) RequestShownHuntMapPoints(nestOnly: true);
            if (NextClassicMapButton("原生窗口"))
            {
                SetClassicUi(false);
                return;
            }
            if (huntMapBoard is not { } board) return;
            if (board.HistoryLabel is { } historyLabel && NextClassicMapButton(historyLabel))
            {
                ToggleHuntMapHistory();
                if (huntMapBoard is not { } updated) return;
                board = updated;
            }
            if (board.NextLineLabel is { } lineLabel && NextClassicMapButton(lineLabel))
            {
                CycleHuntPointMapLine();
                if (huntMapBoard is not { } updated) return;
                board = updated;
            }
            PrepareClassicMap(board);
            ImGui.TextWrapped(board.Title);
            if (!string.IsNullOrWhiteSpace(classicRefreshMessage)) ImGui.TextWrapped(classicRefreshMessage);
            if (board.Texture == null)
            {
                ImGui.TextUnformatted("当前地点没有可用的本地地图。");
                return;
            }
            ImGui.TextWrapped(classicMapMarkers.Length == 0 ? "当前地图没有可绘制的点位。" : "绿：剩余　红：排除　灰：未核实");

            var space = ImGui.GetContentRegionAvail();
            if (space.X < 1 || space.Y < 1) return;
            var style = ImGui.GetStyle();
            float listWidth = ImGui.CalcTextSize("触发点#999  (40.00, 40.00)").X + style.ScrollbarSize + 2 * style.FramePadding.X + 18;
            bool hasList = classicMapMarkers.Length > 0;
            bool wide = hasList && space.X >= listWidth + Math.Max(260, 15 * ImGui.GetFontSize());
            var mapSpace = space;
            if (wide) mapSpace.X -= listWidth + style.ItemSpacing.X;
            else if (hasList) mapSpace.Y = Math.Max(1, Math.Min(space.X, space.Y * .60f));
            int clicked = DrawClassicMapCanvas(mapSpace);
            if (!hasList) return;
            if (wide) ImGui.SameLine();
            DrawClassicPointList(clicked);
        }
        finally
        {
            ImGui.End();
            if (!open) ClearHuntPointMap();
        }
    }

    private static bool NextClassicMapButton(string label)
    {
        var style = ImGui.GetStyle();
        float rightEdge = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        if (ImGui.GetItemRectMax().X + style.ItemSpacing.X + ImGui.CalcTextSize(label).X + 2 * style.FramePadding.X <= rightEdge)
            ImGui.SameLine();
        return ImGui.SmallButton(label);
    }

    private int DrawClassicMapCanvas(Vector2 size)
    {
        bool visible = ImGui.BeginChild("##map", size, false, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        try
        {
            if (!visible) return -1;
            if (classicMapTexture == null)
            {
                ImGui.TextUnformatted("游戏地图纹理暂不可用。");
                return -1;
            }
            if (!classicMapTexture.TryGetWrap(out var wrap, out var error))
            {
                ImGui.TextUnformatted(error == null ? "正在读取游戏地图纹理…" : "游戏地图纹理暂不可用。");
                return -1;
            }
            var rect = HuntPointProjection.Fit(ImGui.GetContentRegionAvail(), wrap.Size);
            if (rect.Size.X < 1 || rect.Size.Y < 1) return -1;
            var start = ImGui.GetCursorScreenPos() + rect.Position;
            ImGui.SetCursorScreenPos(start);
            ImGui.Image(wrap.Handle, rect.Size, Vector2.Zero, Vector2.One, Vector4.One);
            bool hovered = ImGui.IsItemHovered();
            Vector2 mouse = ImGui.GetMousePos();
            float scale = Math.Clamp(ImGui.GetFontSize() / 16f, .85f, 2f);
            float bestDistance = 100 * scale * scale;
            int hit = -1;
            var dl = ImGui.GetWindowDrawList();
            for (int i = 0; i < classicMapMarkers.Length; i++)
            {
                var marker = classicMapMarkers[i];
                var pos = start + marker.Uv * rect.Size;
                if (hovered)
                {
                    float distance = Vector2.DistanceSquared(pos, mouse);
                    if (distance <= bestDistance) { hit = i; bestDistance = distance; }
                }
                if (i == classicMapSelection) dl.AddCircleFilled(pos, 7.5f * scale, ImGui.GetColorU32(new Vector4(1, .84f, 0, 1)), 24);
                dl.AddCircleFilled(pos, 6 * scale, ImGui.GetColorU32(new Vector4(0, 0, 0, 1)), 24);
                dl.AddCircleFilled(pos, 5 * scale, ClassicMarkerColor(marker.Point.Kind), 24);
            }
            if (hit < 0) return -1;
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            ImGui.SetTooltip(classicMapMarkers[hit].Tooltip);
            if (!ImGui.IsMouseClicked(ImGuiMouseButton.Left)) return -1;
            SelectClassicPoint(hit);
            return hit;
        }
        finally { ImGui.EndChild(); }
    }

    private void DrawClassicPointList(int scrollTo)
    {
        bool visible = ImGui.BeginChild("##coordinates", Vector2.Zero);
        try
        {
            if (!visible) return;
            for (int i = 0; i < classicMapMarkers.Length; i++)
            {
                var marker = classicMapMarkers[i];
                ImGui.AlignTextToFramePadding();
                var center = ImGui.GetCursorScreenPos() + new Vector2(6, ImGui.GetFrameHeight() / 2);
                ImGui.GetWindowDrawList().AddCircleFilled(center, 5, ImGui.GetColorU32(new Vector4(0, 0, 0, 1)), 16);
                ImGui.GetWindowDrawList().AddCircleFilled(center, 4, ClassicMarkerColor(marker.Point.Kind), 16);
                ImGui.Dummy(new Vector2(12, ImGui.GetFrameHeight()));
                ImGui.SameLine();
                if (ImGui.Selectable(marker.Label, i == classicMapSelection, ImGuiSelectableFlags.None, new Vector2(0, ImGui.GetFrameHeight())))
                    SelectClassicPoint(i);
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(marker.Tooltip);
                if (i == scrollTo) ImGui.SetScrollHereY(.5f);
            }
        }
        finally { ImGui.EndChild(); }
    }

    private static uint ClassicMarkerColor(SpawnPointKind kind) => ImGui.GetColorU32(kind switch
    {
        SpawnPointKind.Remaining => new Vector4(0, 1, 0, 1),
        SpawnPointKind.Excluded => new Vector4(1, .19f, .21f, 1),
        _ => new Vector4(.82f, .84f, .86f, 1)
    });

    private void SelectClassicPoint(int index)
    {
        classicMapSelection = index;
        FlagHuntMapMarker(classicMapMarkers[index].Point);
    }
}
