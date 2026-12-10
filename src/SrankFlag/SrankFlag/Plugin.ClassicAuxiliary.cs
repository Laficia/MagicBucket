using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;

namespace SrankFlag;

public sealed partial class Plugin
{
    private SettingsActions? classicSettingsActions;
    private HistoryActions? classicHistoryActions;
    private AutoWindowActions? classicAutoActions;
    private HudActions? classicHudActions;
    private HistorySnapshot? classicHistory;
    private AutoWindowSnapshot? classicAuto;
    private HudSnapshot? classicHud;
    private AssistBoard? classicAssist;
    private long nextClassicAuto, nextClassicHistory, nextClassicHud;
    private readonly Dictionary<string, Vector2> requestedClassicSizes = new(StringComparer.OrdinalIgnoreCase);

    private bool ResizeBucketWindow(string name, int width, int height)
    {
        name = name.ToLowerInvariant();
        if (!ClassicUi) return nativeHud?.ResizeWindow(name, width, height) == true;
        if (name is not ("main" or "map" or "assist" or "settings" or "history" or "auto" or "hud" or "conditions" or "watch" or "hidden")) return false;
        requestedClassicSizes[name] = new(width, height);
        return true;
    }

    private void SetNextClassicSize(string name, Vector2 defaultSize)
    {
        if (requestedClassicSizes.Remove(name, out var size)) ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        else ImGui.SetNextWindowSize(defaultSize, ImGuiCond.FirstUseEver);
    }

    private void DrawClassicAuxiliary()
    {
        if (settingsWindowOpen) AuxWindow("settings", "魔法水桶 · 设置###MagicBucketClassicSettings", ref settingsWindowOpen, new(370, 370), ClassicSettingsBody);
        if (historyWindowOpen) AuxWindow("history", "魔法水桶 · S 怪历史###MagicBucketClassicHistory", ref historyWindowOpen, new(640, 460), ClassicHistoryBody);
        if (autoRunOpen) AuxWindow("auto", "魔法水桶 · 自动前往###MagicBucketClassicAuto", ref autoRunOpen, new(490, 610), ClassicAutoBody);
        if (autoHudOpen) AuxWindow("hud", "魔法水桶 · 触发悬浮窗###MagicBucketClassicHud", ref autoHudOpen, new(340, 325), ClassicHudBody);
        if (spawnAssistOpen) AuxWindow("assist", "魔法水桶 · S 怪触发助手###MagicBucketClassicAssist", ref spawnAssistOpen, new(540, 510), ClassicAssistBody);
    }

    private void AuxWindow(string name, string title, ref bool open, Vector2 size, Action draw)
    {
        if (!ClassicUi) return;
        float scale = ImGuiHelpers.GlobalScale;
        SetNextClassicSize(name, size * scale);
        ImGui.SetNextWindowSizeConstraints(new Vector2(220, 150) * scale, new Vector2(float.MaxValue));
        bool visible = ImGui.Begin(title, ref open);
        try { if (visible && open) draw(); }
        finally { ImGui.End(); }
    }

    private static void AuxText(string value)
    {
        if (!string.IsNullOrWhiteSpace(value)) ImGui.TextWrapped(value);
    }

    private static void AuxSameLine(string nextLabel, float extraWidth = 20)
    {
        float right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        if (ImGui.GetItemRectMax().X + ImGui.GetStyle().ItemSpacing.X + ImGui.CalcTextSize(nextLabel).X + extraWidth < right)
            ImGui.SameLine();
    }

    private void ClassicSettingsBody()
    {
        var s = BuildSettingsSnapshot();
        var a = classicSettingsActions ??= BuildSettingsActions();
        if (ImGui.Button("原生窗口")) { SetClassicUi(false); return; }
        void Toggle(string key, string label, bool value) { if (ImGui.Checkbox(label, ref value)) a.Toggle(key); }
        ImGui.Separator();
        Toggle("main", "显示主窗口", s.ShowMain);
        Toggle("auto", "显示自动前往窗口", s.ShowAuto);
        Toggle("hud", "显示触发悬浮窗", s.ShowHud);
        Toggle("conditions", "显示条件订阅", s.ShowConditions);
        ImGui.Separator();
        Toggle("summon", "自动召唤宠物", s.AutoSummon);
        Toggle("leave", "独身自动退本", s.AutoLeave);
        Toggle("return", "倒地自动确认返回", s.ConfirmReturn);
        ImGui.Separator();
        AuxText(s.Status);
        if (ImGui.Button("立即刷新数据")) a.Refresh();
    }

    private static readonly (HistoryFilter Filter, string Name)[] ClassicHistoryFilters =
        [(HistoryFilter.All, "全部"), (HistoryFilter.KillOnly, "击杀"), (HistoryFilter.SpawnOnly, "出生"),
         (HistoryFilter.SonarOnly, "Sonar"), (HistoryFilter.MainSiteOnly, "主站")];

    private void ClassicHistoryBody()
    {
        long now = Environment.TickCount64;
        if (classicHistory == null || now >= nextClassicHistory)
        {
            classicHistory = BuildHistorySnapshot();
            nextClassicHistory = now + 500;
        }
        var s = classicHistory;
        var a = classicHistoryActions ??= BuildHistoryActions();
        for (int index = 0; index < ClassicHistoryFilters.Length; index++)
        {
            var (filter, name) = ClassicHistoryFilters[index];
            if (index > 0) AuxSameLine(name, 32);
            if (ImGui.RadioButton(name, s.Filter == filter)) { a.SetFilter(filter); nextClassicHistory = 0; }
        }
        if (ImGui.Button("上一页") && s.Page > 0) { a.PageBy(-1); nextClassicHistory = 0; }
        AuxSameLine("下一页");
        if (ImGui.Button("下一页") && s.Page + 1 < s.PageCount) { a.PageBy(1); nextClassicHistory = 0; }
        AuxSameLine("页数");
        ImGui.TextUnformatted($"{s.Page + 1} / {s.PageCount}");
        AuxSameLine("清空历史");
        if (ImGui.Button("清空历史")) ImGui.OpenPopup("clear_history");
        if (ImGui.BeginPopup("clear_history"))
        {
            ImGui.TextUnformatted($"清空全部 {s.AllTotal} 条历史记录？");
            if (ImGui.Button("清空")) { a.Clear(); nextClassicHistory = 0; ImGui.CloseCurrentPopup(); }
            ImGui.SameLine();
            if (ImGui.Button("取消")) ImGui.CloseCurrentPopup();
            ImGui.EndPopup();
        }
        AuxText(s.Status);
        if (!ImGui.BeginTable("records", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.ScrollY)) return;
        try
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            foreach (string column in ClassicHistoryColumns) ImGui.TableSetupColumn(column);
            ImGui.TableHeadersRow();
            foreach (var row in s.Rows)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn(); ImGui.TextUnformatted(DateTimeOffset.FromUnixTimeSeconds((long)row.EventTime).ToLocalTime().ToString("MM-dd HH:mm:ss"));
                ImGui.TableNextColumn(); ImGui.TextUnformatted(row.MonsterName); if (ImGui.IsItemHovered()) ImGui.SetTooltip(row.MapName);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(row.ServerName);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted((row.EventType == HistoryEventType.Kill ? "击杀" : "出生") + " · " +
                    (row.Source switch { HistorySource.Sonar => "Sonar", HistorySource.Bear => "熊站", HistorySource.Nest => "雀巢", _ => "主站" }));
            }
        }
        finally { ImGui.EndTable(); }
    }
    private static readonly string[] ClassicHistoryColumns = ["时间", "S 怪", "服务器", "事件 / 来源"];

    private void ClassicHudBody()
    {
        long now = Environment.TickCount64;
        if (classicHud == null || now >= nextClassicHud)
        {
            classicHud = BuildHudSnapshot();
            nextClassicHud = now + 300;
        }
        var s = classicHud;
        var a = classicHudActions ??= BuildHudActions();
        AuxText(s.Badge); AuxText(s.Progress); AuxText(s.Job); AuxText(s.Map); AuxText(s.Next); AuxText(s.Status);
        ImGui.Separator();
        if (ImGui.Button(s.Primary)) { a.Primary(); nextClassicHud = 0; }
        if (ImGui.Button("停止这只，去下一个")) { a.Skip(); nextClassicHud = 0; }
        if (ImGui.Button("停止整队")) { a.Stop(); nextClassicHud = 0; }
        if (ImGui.Button("重新开始")) { a.Restart(); nextClassicHud = 0; }
    }

    private void ClassicAutoBody()
    {
        long now = Environment.TickCount64;
        if (classicAuto == null || now >= nextClassicAuto)
        {
            classicAuto = BuildAutoWindowSnapshot();
            nextClassicAuto = now + 400;
        }
        var s = classicAuto;
        var a = classicAutoActions ??= BuildAutoWindowActions();
        void Run(Action action) { action(); nextClassicAuto = 0; }
        if (s.ShowHitBar)
        {
            AuxText(s.Hit1); AuxText(s.Hit2);
            if (ImGui.Button("清除提示")) Run(a.ClearHit);
        }
        if (ImGui.RadioButton("分组", s.StyleGroup)) Run(a.GroupStyle);
        AuxSameLine("卡片", 32);
        if (ImGui.RadioButton("卡片", s.StyleCard)) Run(a.CardStyle);
        bool only = s.OnlyOpen, hud = s.HudOpen, all = s.AllWorlds;
        if (ImGui.Checkbox("只看开闸", ref only)) Run(a.ToggleOnlyOpen);
        AuxSameLine("触发悬浮窗", 32);
        if (ImGui.Checkbox("触发悬浮窗", ref hud)) Run(a.ToggleHud);
        if (ImGui.Checkbox("全部服务器", ref all)) Run(a.ToggleAllWorlds);
        if (!s.AllWorlds)
        {
            AuxSameLine("全选服");
            if (ImGui.Button("全选服")) Run(a.SelectAllWorlds);
            AuxSameLine("清空服");
            if (ImGui.Button("清空服")) Run(a.ClearWorlds);
            for (int i = 0; i < s.Worlds.Count; i++)
            {
                if (i > 0) AuxSameLine(s.Worlds[i], 32);
                bool on = s.WorldOn[i];
                if (ImGui.Checkbox(s.Worlds[i], ref on)) { a.ToggleWorld(s.Worlds[i]); nextClassicAuto = 0; }
            }
        }
        AuxText(s.WorldCaption); AuxText(s.Counts);
        if (ImGui.Button(s.RunLabel)) Run(a.StartStop);
        AuxText(s.Status); AuxText(s.Skipped);
        ImGui.Separator();
        AuxText(s.QueueTitle);
        foreach (var line in s.QueueLines) AuxText(line);
        ImGui.Separator();
        if (ImGui.Button("上一页") && s.Page > 0) Run(a.PrevPage);
        AuxSameLine("下一页");
        if (ImGui.Button("下一页") && s.Page + 1 < s.PageCount) Run(a.NextPage);
        AuxSameLine("页数");
        ImGui.TextUnformatted($"{s.Page + 1} / {Math.Max(1, s.PageCount)}");
        for (int i = s.Page * 16; i < s.Hunts.Count && i < (s.Page + 1) * 16; i++)
        {
            var h = s.Hunts[i];
            bool on = h.Checked;
            ImGui.PushID(h.Key);
            if (ImGui.Checkbox(h.Label, ref on)) { a.ToggleHunt(h.Key); nextClassicAuto = 0; }
            if (!s.StyleCard) AuxSameLine(h.Right);
            AuxText(h.Right);
            if (s.StyleCard) ImGui.Separator();
            ImGui.PopID();
        }
        AuxText(s.Hints);
    }

    private static readonly string[] ClassicAssistTabs = ["施工", "地图点位", "尝试记录", "设置", "联机"];
    private void ClassicAssistBody()
    {
        long now = Environment.TickCount64;
        if (classicAssist == null || classicAssist.Tab != assistTab || now >= nextAssistWindow)
        {
            classicAssist = BuildAssistBoard();
            nextAssistWindow = now + 500;
        }
        var s = classicAssist;
        AuxText(s.Title);
        for (int i = 0; i < ClassicAssistTabs.Length; i++)
        {
            if (i > 0) AuxSameLine(ClassicAssistTabs[i], 34);
            if (ImGui.RadioButton(ClassicAssistTabs[i], i == assistTab) && i != assistTab)
            {
                assistTab = i;
                resetConfirmScope = null;
                nextAssistWindow = 0;
            }
        }
        ImGui.Separator();
        bool draw = ImGui.BeginChild("assist_rows_" + s.Tab, Vector2.Zero);
        try
        {
            if (!draw || s.Tab != assistTab) return;
            for (int i = 0; i < s.Lines.Count; i++)
            {
                var line = s.Lines[i];
                ImGui.PushID(i);
                AuxText(line.Text);
                for (int j = 0; j < line.Choices.Length; j++)
                {
                    var choice = line.Choices[j];
                    if (j > 0) AuxSameLine(choice.Label);
                    if (ImGui.Button(choice.Label)) { choice.Click(); nextAssistWindow = 0; }
                }
                ImGui.PopID();
            }
        }
        finally { ImGui.EndChild(); }
    }
}
