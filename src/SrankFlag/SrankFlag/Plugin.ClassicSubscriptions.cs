using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace SrankFlag;

public sealed partial class Plugin
{
    private ConditionSnapshot? classicConditions, classicWatch;
    private ConditionActions? classicConditionActions, classicFloatingActions;
    private HiddenHuntActions? classicHiddenActions;
    private HiddenHuntSnapshot? classicHidden;
    private IReadOnlyCollection<string>? classicHiddenKeys;

    private void DrawClassicSubscriptions()
    {
        if (!conditionWindowOpen) classicConditions = null;
        if (!conditionFloatingOpen) classicWatch = null;
        if (conditionWindowOpen || conditionFloatingOpen)
        {
            bool expired = (DateTime.UtcNow - lastConditionBuildUtc).TotalSeconds >= 1;
            if (conditionWindowOpen && (classicConditions == null || expired)) classicConditions = BuildConditionSnapshot();
            if (conditionFloatingOpen && (classicWatch == null || expired)) classicWatch = BuildConditionSnapshot(floating: true);
            if (expired) lastConditionBuildUtc = DateTime.UtcNow;
            if (conditionWindowOpen && classicConditions != null) DrawClassicConditionWindow(classicConditions);
            if (conditionFloatingOpen && classicWatch != null) DrawClassicConditionOverlay(classicWatch);
        }
        if (ClassicUi && hiddenHuntsOpen) DrawClassicHiddenWindow();
    }

    private void ClassicSubscriptionWindowSize(string name, float width, float height, float minimumWidth)
    {
        float scale = ImGuiHelpers.GlobalScale;
        SetNextClassicSize(name, new Vector2(width, height) * scale);
        ImGui.SetNextWindowSizeConstraints(new Vector2(minimumWidth, 150) * scale, new Vector2(float.MaxValue));
    }

    private static Vector4 ClassicConditionTint(Vector4 raw) =>
        NativePalette.Text(raw, ImGui.GetStyle().Colors[(int)ImGuiCol.Text]);

    private static void DrawClassicConditionText(string value, Vector4 color)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, ClassicConditionTint(color));
        ImGui.TextUnformatted(value);
        ImGui.PopStyleColor();
    }

    private static void ClassicConditionTip(ConditionEntry row)
    {
        if (!ImGui.IsItemHovered()) return;
        ImGui.BeginTooltip();
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + ImGui.GetFontSize() * 27);
        ImGui.TextUnformatted(row.Method);
        ImGui.TextUnformatted(row.Rule);
        foreach (var world in row.Worlds) ImGui.TextUnformatted(world.Name + " · " + world.Detail);
        ImGui.PopTextWrapPos();
        ImGui.EndTooltip();
    }

    private static void DrawClassicConditionRows(ConditionSnapshot snapshot, bool floating)
    {
        foreach (var row in snapshot.Rows)
        {
            ImGui.TextUnformatted(row.Name);
            ClassicConditionTip(row);
            string timer = floating && row.Phase is ConditionPhase.Active or ConditionPhase.Waiting or ConditionPhase.Soon
                ? HuntWindowDisplay.Countdown(row.Seconds) : row.Timer;
            float timerWidth = ImGui.CalcTextSize(timer).X;
            float startX = ImGui.GetCursorPosX();
            float remaining = ImGui.GetContentRegionAvail().X;
            if (ImGui.CalcTextSize(row.Name).X + timerWidth + ImGui.GetStyle().ItemSpacing.X <= remaining)
                ImGui.SameLine(startX + remaining - timerWidth);
            if (row.Phase is ConditionPhase.Waiting or ConditionPhase.Soon or ConditionPhase.Active)
                DrawClassicConditionText(timer, NativeTheme.ConditionColor(row.Phase));
            else ImGui.TextDisabled(timer);
            ClassicConditionTip(row);
            bool first = true;
            float used = 0;
            foreach (var world in row.Worlds)
            {
                if (!(world.Ready || world.Name == row.PinnedWorld)) continue;
                float width = ImGui.CalcTextSize(world.Name).X;
                float gap = ImGui.GetStyle().ItemSpacing.X;
                if (!first && used + gap + width <= remaining) { ImGui.SameLine(); used += gap; }
                else used = 0;
                DrawClassicConditionText(world.Name, ServerColors.ForWorld(world.Name));
                if (ImGui.IsItemHovered()) ImGui.SetTooltip(world.Detail);
                used += width;
                first = false;
            }
            if (first) ImGui.TextDisabled("暂无已开闸服务器");
            ImGui.Separator();
        }
        if (snapshot.Rows.Count == 0) ImGui.TextDisabled("暂无匹配的订阅，可在订阅管理中添加。");
    }

    private void DrawClassicConditionWindow(ConditionSnapshot snapshot)
    {
        var actions = classicConditionActions ??= BuildConditionActions();
        ClassicSubscriptionWindowSize("conditions", 440, 500, 280);
        bool body = ImGui.Begin("魔法水桶 · 条件订阅###MagicBucketClassicConditions", ref conditionWindowOpen);
        try
        {
            if (!body) return;
            ImGui.TextUnformatted($"{snapshot.Dc} · 已订阅 {snapshot.Subscribed}/{snapshot.Total}");
            if (ImGui.Button(snapshot.OnlySubscribed ? "订阅管理" : "查看提醒")) actions.ToggleView();
            ImGui.SameLine();
            if (ImGui.Button("悬浮窗")) actions.ToggleFloating();
            if (!snapshot.OnlySubscribed)
            {
                ImGui.SetNextItemWidth(-1);
                string query = conditionSearch;
                if (ImGui.InputTextWithHint("##条件搜索", "搜索怪物或服务器", ref query, 128)) actions.Search(query);
                if (ImGui.SmallButton("全选怪种")) actions.SelectAll(true);
                ImGui.SameLine();
                if (ImGui.SmallButton("取消全选")) actions.SelectAll(false);
            }
            ImGui.Separator();
            bool visible = ImGui.BeginChild(snapshot.OnlySubscribed ? "##提醒列表" : "##订阅管理列表", Vector2.Zero);
            try
            {
                if (!visible) return;
                if (snapshot.OnlySubscribed) DrawClassicConditionRows(snapshot, false);
                else
                {
                    foreach (var row in snapshot.Rows)
                    {
                        bool on = row.Subscribed;
                        string label = row.PinnedWorld.Length == 0 ? row.Name : row.PinnedWorld + " · " + row.Name;
                        ImGui.PushID(row.Key);
                        if (ImGui.Checkbox(label, ref on)) actions.Toggle(row.Key);
                        ClassicConditionTip(row);
                        ImGui.PopID();
                    }
                    if (snapshot.Rows.Count == 0) ImGui.TextDisabled("没有匹配的怪物或服务器。");
                }
            }
            finally { ImGui.EndChild(); }
        }
        finally { ImGui.End(); }
    }

    private void DrawClassicConditionOverlay(ConditionSnapshot snapshot)
    {
        var actions = classicFloatingActions ??= BuildConditionFloatingActions();
        ClassicSubscriptionWindowSize("watch", 320, 260, 230);
        bool body = ImGui.Begin("魔法水桶 · 订阅悬浮窗###MagicBucketClassicWatch", ref conditionFloatingOpen,
            prefs.classicWatchPositionLocked ? ImGuiWindowFlags.NoMove : ImGuiWindowFlags.None);
        bool returnToNative = false;
        try
        {
            if (!body) return;
            DrawClassicConditionRows(snapshot, true);
            if (ImGui.BeginPopupContextWindow("##悬浮窗操作"))
            {
                if (ImGui.MenuItem("订阅管理")) actions.ToggleView();
                if (ImGui.MenuItem(prefs.classicWatchPositionLocked ? "解锁位置" : "锁定位置"))
                {
                    prefs.classicWatchPositionLocked = !prefs.classicWatchPositionLocked;
                    SavePrefs();
                }
                ImGui.Separator();
                if (ImGui.MenuItem("切回游戏原生界面")) returnToNative = true;
                ImGui.EndPopup();
            }
        }
        finally { ImGui.End(); }
        if (returnToNative) SetClassicUi(false);
    }

    private void DrawClassicHiddenWindow()
    {
        var actions = classicHiddenActions ??= BuildHiddenHuntActions();
        if (classicHidden == null || !ReferenceEquals(classicHiddenKeys, Visibility.Hidden))
        {
            classicHiddenKeys = Visibility.Hidden;
            classicHidden = BuildHiddenHuntSnapshot();
        }
        ClassicSubscriptionWindowSize("hidden", 330, 360, 230);
        bool body = ImGui.Begin("魔法水桶 · 已隐藏###MagicBucketClassicHidden", ref hiddenHuntsOpen);
        try
        {
            if (!body) return;
            ImGui.TextUnformatted($"已隐藏 {classicHidden.Rows.Count} 种 S 怪");
            if (classicHidden.Rows.Count == 0) { ImGui.TextDisabled("没有隐藏的 S 怪。"); return; }
            if (ImGui.Button("全部恢复")) actions.RestoreAll();
            ImGui.Separator();
            foreach (var row in classicHidden.Rows)
            {
                ImGui.PushID(row.En);
                if (ImGui.SmallButton("恢复")) actions.Restore(row.En);
                ImGui.SameLine();
                ImGui.TextUnformatted(row.Name);
                ImGui.PopID();
            }
        }
        finally { ImGui.End(); }
    }
}
