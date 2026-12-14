using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace SrankFlag;

public sealed partial class Plugin
{
    private string mainSelectedKey = "";
    private string classicRevealKey = "";
    private MainActions? classicMainActions;
    private MainSnapshot? classicMainData;
    private long nextClassicMain;
    private int classicSort = -1;
    private bool classicAscending;
    private readonly Dictionary<string, Vector4> classicWorldColors = new(StringComparer.Ordinal);
    private Vector4 classicPaletteText;
    private readonly Dictionary<bool, Vector4> classicCountdownColors = new();
    private readonly Dictionary<string, ClassicHuntLabel> classicHuntLabels = new(StringComparer.Ordinal);
    private (float Width, float FontSize, float Gap, ImFontPtr Font) classicLabelMetrics;

    private readonly record struct ClassicLabelRun(string Text, Vector2 Offset, Vector2 Size, float WrapWidth);
    private readonly record struct ClassicHuntLabel(ClassicLabelRun Name, ClassicLabelRun? Window, ClassicLabelRun? Trigger, float Height);

    private void InvalidateClassicMain() => nextClassicMain = 0;

    private void FocusMainDetail(string key)
    {
        mainSelectedKey = mainExpandedKey = classicRevealKey = key;
        InvalidateClassicMain();
        nativeHud?.ForceMainRefresh();
    }

    private void DrawClassicMain()
    {
        if (!mainWindowOpen) return;
        float scale = ImGuiHelpers.GlobalScale;
        SetNextClassicSize("main", new Vector2(640, 680) * scale);
        ImGui.SetNextWindowSizeConstraints(new Vector2(335, 300) * scale, new Vector2(float.MaxValue));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14, 12) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(6, 6) * scale);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4 * scale);
        bool draw = ImGui.Begin("魔法水桶 · S 怪速查###MagicBucketClassicMain", ref mainWindowOpen);
        try
        {
            if (!draw) return;
            var textColor = ImGui.GetStyle().Colors[(int)ImGuiCol.Text];
            if (textColor != classicPaletteText)
            {
                classicPaletteText = textColor;
                classicWorldColors.Clear();
                classicCountdownColors.Clear();
            }
            var actions = classicMainActions ??= BuildMainActions();
            long now = Environment.TickCount64;
            if (classicMainData == null || now >= nextClassicMain)
            {
                classicMainData = BuildMainSnapshot();
                nextClassicMain = now + 350;
                SortClassicRows(classicMainData);
            }
            var data = classicMainData;
            if (ImGui.Button("原生窗口")) { SetClassicUi(false); return; }
            ClassicToolbarButton("触发助手", actions.OpenSpawnAssist);
            ClassicToolbarButton("条件订阅", actions.OpenConditions);
            ClassicToolbarButton("悬浮窗", actions.OpenWatch);
            ClassicToolbarButton("已隐藏", actions.OpenHidden);
            ClassicToolbarButton("历史", actions.OpenHistory);
            ClassicToolbarButton("设置", actions.OpenSettings);
            ClassicToolbarButton("前往", actions.OpenAuto);
            ClassicToolbarButton("停止", actions.StopAll);
            string search = mainFilters.Search;
            ImGui.SetNextItemWidth(MathF.Min(210 * scale, ImGui.GetContentRegionAvail().X * .55f));
            if (ImGui.InputTextWithHint("##classicSearch", "搜索怪名 / 地图", ref search, 100))
            { actions.Search(search); InvalidateClassicMain(); }
            ClassicSameLine(data.Fetching ? "加载中…" : "刷新");
            if (ImGui.Button(data.Fetching ? "加载中…###refresh" : "刷新###refresh")) { actions.Refresh(); InvalidateClassicMain(); }
            bool open = data.OnlyOpen;
            ClassicSameLine("开闸", ImGui.GetFrameHeight());
            if (ImGui.Checkbox("开闸", ref open)) { actions.ToggleOnlyOpen(); InvalidateClassicMain(); }
            string worlds = data.WorldMenuLabel.Length == 0 ? "服务器" : data.WorldMenuLabel;
            ClassicSameLine(worlds);
            if (ImGui.Button(worlds + "###classicWorlds")) ImGui.OpenPopup("classicWorldFilter");
            ImGui.TextUnformatted("大区");
            bool allDcs = data.Dcs.Count > 0 && data.SelectedDcs.Count == data.Dcs.Count;
            ClassicSameLine("全区", ImGui.GetFrameHeight());
            if (ImGui.Checkbox("全区", ref allDcs)) { actions.SelectDc("ALL"); InvalidateClassicMain(); }
            foreach (string dc in data.Dcs)
            {
                bool selected = data.SelectedDcs.Contains(dc);
                ClassicSameLine(dc, ImGui.GetFrameHeight());
                if (ImGui.Checkbox(dc, ref selected)) { actions.SelectDc(dc); InvalidateClassicMain(); }
            }
            ClassicSameLine("仅本区");
            if (ImGui.Button("仅本区")) { actions.SelectDc("CURRENT"); InvalidateClassicMain(); }
            ImGui.TextUnformatted("版本");
            for (int index = 0; index < data.PatchKeys.Count; index++)
            {
                string label = data.PatchLabels[index], key = data.PatchKeys[index];
                bool selected = data.PatchOn[index];
                ClassicSameLine(label, ImGui.GetFrameHeight());
                if (ImGui.Checkbox(label, ref selected)) { actions.TogglePatch(key); InvalidateClassicMain(); }
                if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) { actions.SelectPatch(key); InvalidateClassicMain(); }
            }
            ImGui.Separator();
            ImGui.TextUnformatted(data.Counts);
            if (data.Status.Length > 0) ImGui.TextWrapped(data.Status);
            float width = MathF.Max(1, ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ScrollbarSize);
            // Reserve measured text widths even when the user's font and UI scales differ.
            float gap = 6 * scale;
            float serverMin = MathF.Max(ImGui.CalcTextSize("伊修加德").X,
                ImGui.CalcTextSize("服务器 ↕").X + 2 * ImGui.GetStyle().FramePadding.X) + gap;
            float serverWidth = MathF.Max(serverMin, Math.Clamp(width * .24f, 70 * scale, 150 * scale));
            float valueWidth = Math.Clamp(width * .24f, 84 * scale, 155 * scale);
            if (!data.OnlyOpen) valueWidth = MathF.Max(valueWidth, ImGui.CalcTextSize("888:88:88").X + gap);
            float barX = MathF.Max(serverWidth + 1, width - valueWidth);
            DrawClassicHeaders(data, actions, serverWidth, barX);
            bool showRows = ImGui.BeginChild("classicHunts", Vector2.Zero);
            try { if (showRows) DrawClassicHunts(data, actions, scale, width, serverWidth, valueWidth, barX); }
            finally { ImGui.EndChild(); }
        }
        finally { ImGui.End(); ImGui.PopStyleVar(3); }
    }

    private static void ClassicSameLine(string label, float extra = 0)
    {
        float right = ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X;
        float required = ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2 + extra;
        if (right + required <= ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X) ImGui.SameLine();
    }

    private static void ClassicToolbarButton(string label, Action click)
    {
        ClassicSameLine(label);
        if (ImGui.Button(label)) click();
    }

    private void SortClassicRows(MainSnapshot data)
    {
        if (classicSort < 0) return;
        data.Hunts.Sort((left, right) =>
        {
            int result = classicSort switch
            {
                0 => string.CompareOrdinal(left.World, right.World),
                1 => string.CompareOrdinal(left.Cn, right.Cn),
                _ => data.OnlyOpen ? left.PctValue.CompareTo(right.PctValue) : left.EtaSeconds.CompareTo(right.EtaSeconds)
            };
            return result == 0 ? string.CompareOrdinal(left.Key, right.Key) : classicAscending ? result : -result;
        });
    }

    private void DrawClassicHeaders(MainSnapshot data, MainActions actions, float serverWidth, float barX)
    {
        float start = ImGui.GetCursorPosX();
        for (int index = 0; index < 3; index++)
        {
            if (index > 0) ImGui.SameLine(start + (index == 1 ? serverWidth : barX));
            string label = index == 0 ? "服务器" : index == 1 ? "怪名" : data.OnlyOpen ? "概率" : "距进闸";
            string arrow = index != classicSort ? " ↕" : classicAscending ? " ↑" : " ↓";
            if (ImGui.SmallButton(label + arrow))
            {
                classicAscending = index != classicSort || !classicAscending;
                classicSort = index;
                SortClassicRows(data);
            }
            if (index == 2) continue;
            string popup = index == 0 ? "classicWorldFilter" : "classicHuntFilter";
            if (ImGui.IsItemClicked(ImGuiMouseButton.Right)) ImGui.OpenPopup(popup);
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("左键排序，右键筛选");
            if (ImGui.BeginPopup(popup))
            {
                try
                {
                    if (index == 0)
                    {
                        if (ImGui.SmallButton("全服")) { actions.AllWorlds(); InvalidateClassicMain(); }
                        ImGui.SameLine(); if (ImGui.SmallButton("清空")) { actions.ClearWorlds(); InvalidateClassicMain(); }
                        ImGui.SameLine(); if (ImGui.SmallButton("本服")) { actions.CurrentWorldOnly(); InvalidateClassicMain(); }
                        float secondColumn = ImGui.GetCursorPosX() + ImGui.GetFrameHeight() + ImGui.CalcTextSize("伊修加德").X
                            + ImGui.GetStyle().ItemInnerSpacing.X + ImGui.GetStyle().ItemSpacing.X * 2;
                        for (int item = 0; item < data.Worlds.Count; item++)
                        {
                            if (data.Worlds.Count > 8 && item % 2 == 1) ImGui.SameLine(secondColumn);
                            bool on = data.WorldOn[item];
                            if (ImGui.Checkbox(data.Worlds[item], ref on)) { actions.ToggleWorld(data.Worlds[item]); InvalidateClassicMain(); }
                        }
                    }
                    else foreach (var hunt in data.HuntFilters)
                    {
                        bool on = hunt.IsChecked;
                        if (ImGui.Checkbox(hunt.Label, ref on)) { actions.ToggleHuntFilter(hunt.Key); InvalidateClassicMain(); }
                    }
                }
                finally { ImGui.EndPopup(); }
            }
        }
        ImGui.Separator();
    }

    private void DrawClassicHunts(MainSnapshot data, MainActions actions, float scale, float width, float serverWidth, float valueWidth, float barX)
    {
        if (data.Hunts.Count == 0) ImGui.TextDisabled(data.Ready ? "当前筛选没有匹配的 S 怪" : "暂无数据，可点击刷新");
        float labelWidth = MathF.Max(1, barX - serverWidth - 6 * scale);
        float gap = 6 * scale;
        var metrics = (labelWidth, ImGui.GetFontSize(), gap, ImGui.GetFont());
        if (classicLabelMetrics != metrics)
        {
            classicLabelMetrics = metrics;
            classicHuntLabels.Clear();
        }
        float percentWidth = MathF.Max(53 * scale, ImGui.CalcTextSize("100%").X + 8 * scale);
        foreach (var row in data.Hunts)
        {
            ImGui.PushID(row.Key);
            try
            {
                var at = ImGui.GetCursorScreenPos();
                var label = GetClassicHuntLabel(row, labelWidth, gap);
                float height = MathF.Ceiling(label.Height + 10 * scale);
                bool click = ImGui.Selectable("##hunt", mainSelectedKey == row.Key, ImGuiSelectableFlags.None, new Vector2(width, height));
                bool right = ImGui.IsItemClicked(ImGuiMouseButton.Right);
                if (click || right) actions.SelectRow(row.Key);
                if (right) { actions.Expand(mainExpandedKey == row.Key ? "" : row.Key); InvalidateClassicMain(); }
                if (ImGui.IsItemVisible())
                {
                    uint ink = ImGui.GetColorU32(ImGuiCol.Text);
                    var origin = at + new Vector2(3 * scale, 5 * scale);
                    if (!classicWorldColors.TryGetValue(row.World, out var serverColor))
                        classicWorldColors[row.World] = serverColor = NativePalette.Text(ServerColors.ForWorld(row.World), classicPaletteText);
                    ClassicCell(origin, serverWidth - 4 * scale, ImGui.GetColorU32(serverColor), row.World);
                    var labelAt = origin + new Vector2(serverWidth, 0);
                    var labelEnd = labelAt + new Vector2(labelWidth, label.Height + 1);
                    var draw = ImGui.GetWindowDrawList();
                    draw.PushClipRect(labelAt, labelEnd, true);
                    DrawClassicLabelRun(label.Name, labelAt, ink);
                    if (label.Window is { } window)
                    {
                        if (!classicCountdownColors.TryGetValue(row.ConditionWindowActive, out var color))
                            classicCountdownColors[row.ConditionWindowActive] = color = NativePalette.Text(NativeTheme.MainCountdownColor(row.ConditionWindowActive), classicPaletteText);
                        DrawClassicLabelRun(window, labelAt, ImGui.GetColorU32(color));
                        var clockAt = labelAt + window.Offset;
                        if (ImGui.IsItemHovered() && ImGui.IsMouseHoveringRect(clockAt, clockAt + window.Size))
                            ImGui.SetTooltip(row.ConditionWindowActive ? "距条件结束" : "距条件开始");
                    }
                    if (label.Trigger is { } trigger) DrawClassicLabelRun(trigger, labelAt, ink);
                    draw.PopClipRect();
                    if (data.OnlyOpen)
                    {
                        float meter = MathF.Max(0, valueWidth - percentWidth);
                        var min = origin + new Vector2(barX, ImGui.GetTextLineHeight() * .35f);
                        var max = min + new Vector2(meter, 6 * scale);
                        ImGui.GetWindowDrawList().AddRectFilled(min, max, ImGui.GetColorU32(ImGuiCol.FrameBg));
                        ImGui.GetWindowDrawList().AddRectFilled(min, new Vector2(min.X + meter * (float)Math.Clamp(row.PctValue / 100, 0, 1), max.Y), ImGui.GetColorU32(ImGuiCol.PlotHistogram));
                        ClassicCell(origin + new Vector2(barX + meter + 4 * scale, 0), valueWidth - meter - 6 * scale, ink, row.Pct);
                    }
                    else ClassicCell(origin + new Vector2(barX, 0), valueWidth - 4 * scale, ink, row.Clock);
                }
                if (row.Expanded && classicRevealKey == row.Key) { ImGui.SetScrollHereY(.2f); classicRevealKey = ""; }
                if (row.Expanded) DrawClassicDetail(row, actions);
            }
            finally { ImGui.PopID(); }
        }
    }

    private ClassicHuntLabel GetClassicHuntLabel(MainHuntRow row, float width, float gap)
    {
        if (!classicHuntLabels.TryGetValue(row.Key, out var label)
            || label.Name.Text != row.Cn || (label.Window?.Text ?? "") != row.ConditionWindowLabel
            || label.Trigger.HasValue != row.Triggered)
            classicHuntLabels[row.Key] = label = MeasureClassicHuntLabel(row, width, gap);
        return label;
    }

    private static ClassicHuntLabel MeasureClassicHuntLabel(MainHuntRow row, float width, float gap)
    {
        float x = 0, y = 0, bottom = ImGui.GetTextLineHeight();
        ClassicLabelRun Place(string text)
        {
            var size = ImGui.CalcTextSize(text);
            if (x > 0 && x + size.X > width) { x = 0; y = bottom; }
            var offset = new Vector2(x, y);
            float wrap = size.X > width ? width : 0;
            if (wrap > 0) size = ImGui.CalcTextSize(text, false, wrap);
            x += (wrap > 0 ? width : size.X) + gap;
            bottom = MathF.Max(bottom, y + size.Y);
            return new(text, offset, size, wrap);
        }
        var name = Place(row.Cn);
        ClassicLabelRun? window = row.ConditionWindowLabel.Length > 0 ? Place(row.ConditionWindowLabel) : null;
        ClassicLabelRun? trigger = row.Triggered ? Place("· 已触发") : null;
        return new(name, window, trigger, bottom);
    }

    private static void DrawClassicLabelRun(ClassicLabelRun run, Vector2 origin, uint color) =>
        ImGui.GetWindowDrawList().AddText(ImGui.GetFont(), ImGui.GetFontSize(), origin + run.Offset, color, run.Text, run.WrapWidth);

    private static void ClassicCell(Vector2 pos, float width, uint color, string text)
    {
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(pos, pos + new Vector2(MathF.Max(1, width), ImGui.GetTextLineHeight() + 2), true);
        draw.AddText(pos, color, text);
        draw.PopClipRect();
    }

    private void DrawClassicDetail(MainHuntRow row, MainActions actions)
    {
        ImGui.Indent(10);
        try
        {
            ImGui.TextWrapped(row.World + " · " + row.Map);
            string? method = ConditionCatalog.Find(row.En)?.Method;
            if (!string.IsNullOrEmpty(method)) ImGui.TextWrapped(method);
            if (row.Condition.Length > 0)
            {
                ImGui.PushTextWrapPos(0);
                try { ImGui.TextColored(NativePalette.Text(NativeTheme.ConditionColor(row.ConditionPhase), classicPaletteText), row.Condition); }
                finally { ImGui.PopTextWrapPos(); }
            }
            if (row.ConditionRange.Length > 0) ImGui.TextWrapped(row.ConditionRange);
            if (row.PointsHint.Length > 0) ImGui.TextWrapped(row.PointsHint);
            ImGui.TextDisabled("目的地与操作");
            bool crystal = row.Points.Any(point => point.Aetheryte);
            if (crystal && ImGui.Button("大水晶")) actions.FlagAetheryte(row.Map, row.Cn);
            string watch = row.Watched ? "移出悬浮窗" : "加入悬浮窗";
            if (crystal) ClassicSameLine(watch);
            if (ImGui.Button(watch)) { actions.ToggleWatch(row.En, row.World); InvalidateClassicMain(); }
            if (row.HasPointMap)
            {
                ClassicSameLine("查看点位图");
                if (ImGui.Button("查看点位图")) actions.ViewPointMap(row.En, row.World);
            }
            string primary = row.Triggered ? "已被抢触" : row.HasSpecial ? "执行触发" : "自动前往";
            ClassicSameLine(primary);
            if (ImGui.Button(primary)) actions.Primary(row.En, row.World);
            for (int i = 0; i < row.Points.Count; i++)
            {
                var point = row.Points[i];
                if (point.Special || point.Aetheryte) continue;
                // Different points can round to the same one-decimal coordinate label.
                ImGui.PushID(i);
                try
                {
                    ClassicSameLine(point.Label);
                    if (ImGui.Button(point.Label)) actions.FlagPoint(row.En, row.World, point.Instance, point.X, point.Y);
                }
                finally { ImGui.PopID(); }
            }
        }
        finally { ImGui.Unindent(10); }
    }
}
