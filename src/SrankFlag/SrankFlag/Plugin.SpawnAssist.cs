using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SrankFlag;

public sealed partial class Plugin
{
    private AssistPreferences assistPreferences = new();
    private TriggerCounterService? counterService;
    private bool spawnAssistOpen, assistAllHistory;
    private int assistTab;
    private long nextAssistWindow, nextAssistMaintenance, resetConfirmUntil;
    private CounterScope? resetConfirmScope, lastHintScope;
    private string AssistPreferenceFile => Path.Combine(pi.GetPluginConfigDirectory(), "spawn_assist.json");

    private void InitSpawnAssist()
    {
        try
        {
            assistPreferences = AssistPreferences.Load(AssistPreferenceFile);
        }
        catch (Exception ex)
        {
            assistPreferences = new(Share: false);
            log.Warning(ex, "[魔法水桶] 触发助手设置读取失败，本次未启用水桶联机");
        }
        pi.ActivePluginsChanged += OnAssistPluginsChanged;
        RefreshAssistRelayAvailability();
        try { counterService = new(pi.GetPluginConfigDirectory(), chatGui, CurrentAssistScope, message => log.Warning("[魔法水桶] " + message)) { Enabled = assistPreferences.CountEvents }; }
        catch (Exception ex) { log.Warning(ex, "[魔法水桶] 施工计数初始化失败"); }
        if (counterService != null) counterService.Observed += OnAssistObserved;
    }

    private void SetAssistPreferences(AssistPreferences prefs)
    {
        assistPreferences = prefs;
        if (counterService != null) counterService.Enabled = prefs.CountEvents;
        if (!prefs.Share) StopAssistRelay();
        try
        {
            prefs.Save(AssistPreferenceFile);
        }
        catch (Exception ex) { Print("设置已在本次游戏生效，保存失败：" + ex.Message); }
        nextAssistWindow = 0;
    }

    private CounterScope? CurrentAssistScope()
    {
        if (!clientState.IsLoggedIn || IsZoning() || clientState.TerritoryType == 0) return null;
        string world = CurrentWorldName();
        return world.Length == 0 ? null : new(world, clientState.TerritoryType, (int)clientState.Instance);
    }

    private string HuntGateText(HuntData hunt, string world)
    {
        var death = hunt.worlds.FirstOrDefault(entry => entry.world == world);
        if (death == null || death.lastDeath <= 0) return "暂无本服冷却记录";
        var gate = CalcState(hunt, death.lastDeath, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        return gate.State switch
        {
            "open" => $"已开闸 · {gate.Pct:F0}%",
            "cd" => "距开闸 " + Dur(gate.Eta),
            _ => "暂无本服冷却记录"
        };
    }

    private void TickSpawnServices()
    {
        TickSpawnAssistAlerts(assistPreferences.Nearby, assistPreferences.Instance);
        long now = Environment.TickCount64;
        if (now < nextAssistMaintenance) return;
        nextAssistMaintenance = now + 1000;
        counterService?.Tick();
        TickAssistRelay();
        if (!assistPreferences.ZoneHint) { lastHintScope = null; return; }
        var scope = CurrentAssistScope();
        if (scope == lastHintScope) return;
        lastHintScope = scope;
        if (scope is { } place && HuntAtLocation(new(place.World, place.Territory, (uint)place.Instance)) is { } hunt)
            Print($"[触发助手] {place.World} · {hunt.map} · {hunt.cn}：{HuntGateText(hunt, place.World)}（本地缓存）");
    }

    private void ToggleSpawnAssist()
    {
        CancelPendingWindowClose();
        spawnAssistOpen = !spawnAssistOpen;
        resetConfirmScope = null;
        nextAssistWindow = 0;
    }

    private void TickSpawnAssistWindow()
    {
        long now = Environment.TickCount64;
        if (now < nextAssistWindow) return;
        nextAssistWindow = now + 750;
        nativeHud?.TickSpawnAssist(spawnAssistOpen,
            () => QueueNativeWindowClose(() => spawnAssistOpen = false),
            tab => { assistTab = tab; resetConfirmScope = null; nextAssistWindow = 0; }, BuildAssistBoard);
    }

    private void AtAssistScope(CounterScope expected, Action action)
    {
        nextAssistWindow = 0;
        if (CurrentAssistScope() == expected) action();
        else Print("地点已变化，请在新地图重新选择。");
    }

    private AssistBoard BuildAssistBoard()
    {
        List<AssistLine> lines = [];
        var location = CurrentSpawnLocation();
        var scope = CurrentAssistScope();
        var hunt = location.HasValue ? HuntAtLocation(location.Value) : null;
        string title = location is { } place
            ? $"{place.World} · {TerritoryName(place.Territory)}{(place.Instance > 0 ? $" · {place.Instance}线" : "")}"
            : "等待角色落地";
        if (assistTab == 0 && scope is { Territory: WeeEaCensus.Territory } weeEaScope)
            lines.Add(new(QueryWeeEa(includeOwners: false).Message, new AssistChoice("清点小异亚", () => AtAssistScope(weeEaScope, PrintWeeEa))));
        if (assistTab == 4) BuildRelayLines(lines);
        else if (assistTab == 3)
        {
            var prefs = assistPreferences;
            lines.Add(new("按本机可见的游戏事件自动计数。关闭后仍可手动校正。", new AssistChoice(prefs.CountEvents ? "自动计数：开" : "自动计数：关", () => SetAssistPreferences(assistPreferences with { CountEvents = !assistPreferences.CountEvents }))));
            lines.Add(new("进入狩猎地图时，在聊天栏提示本服的缓存开闸时间。", new AssistChoice(prefs.ZoneHint ? "进图提示：开" : "进图提示：关", () => SetAssistPreferences(assistPreferences with { ZoneHint = !assistPreferences.ZoneHint }))));
            lines.Add(new("发现附近存活的 S / SS 时，在聊天栏提醒。", new AssistChoice(prefs.Nearby ? "目击提醒：开" : "目击提醒：关", () => SetAssistPreferences(assistPreferences with { Nearby = !assistPreferences.Nearby }))));
            lines.Add(new("在游戏信息栏显示当前分线；没有分线时隐藏。", new AssistChoice(prefs.Instance ? "显示分线：开" : "显示分线：关", () => SetAssistPreferences(assistPreferences with { Instance = !assistPreferences.Instance }))));
        }
        else if (assistTab == 2)
        {
            lines.Add(new(assistAllHistory ? "最近 20 条 · 全部地点" : "最近 20 条 · 当前服务器、地图和分线",
                new AssistChoice(assistAllHistory ? "只看当前" : "查看全部", () => { assistAllHistory = !assistAllHistory; nextAssistWindow = 0; })));
            var entries = QuerySpawnAttempts(!assistAllHistory);
            if (entries.Count == 0) lines.Add(new("还没有尝试记录。完成一次施工后，可在「施工」里记录结果。"));
            foreach (var entry in entries)
                lines.Add(new($"{entry.At.ToLocalTime():MM-dd HH:mm} · {entry.World} · {entry.Map}{(entry.Instance > 0 ? $" {entry.Instance}线" : "")} · {entry.Hunt}：{(entry.Success ? "成功" : "失败")}"));
            if (counterService != null)
            {
                foreach (var saved in counterService.Scopes.Where(item => assistAllHistory || item == scope))
                {
                    var counts = CounterRules.All.Where(rule => rule.Territory == saved.Territory && counterService.Get(saved, rule.Key) > 0)
                        .Select(rule => $"{rule.Label} {counterService.Get(saved, rule.Key)}");
                    lines.Add(new($"进行中 · {saved.World} · {TerritoryName(saved.Territory)}{(saved.Instance > 0 ? $" {saved.Instance}线" : "")}：{string.Join("、", counts)}"));
                }
            }
        }
        else if (hunt == null || scope is not { } current)
            lines.Add(new(scope is { Territory: WeeEaCensus.Territory } ? "当前地图的狩猎资料尚未载入。" : "请前往有 S 怪的野外地图。当前服务器、地图和分线会自动识别。"));
        else if (assistTab == 1)
        {
            var points = CurrentSpawnMapPoints();
            lines.Add(new(AssistMapStatus,
                new AssistChoice("查看点位图", () => AtAssistScope(current, OpenCurrentHuntMap)),
                new AssistChoice("获取本服本线点位", () => AtAssistScope(current, RequestAssistMapPoints))));
            lines.Add(new($"{hunt.cn} · {points.Count} 个已知点位。点击坐标在游戏地图上标记。"));
            foreach (var point in points)
                lines.Add(new($"#{point.Id} · {point.Status}", new AssistChoice($"({point.X:F1}, {point.Y:F1})", () => FlagCurrentSpawnPoint(point))));
            if (points.Count == 0) lines.Add(new("当前没有可显示的候选点。"));
        }
        else
        {
            lines.Add(new($"{hunt.cn} · {HuntGateText(hunt, current.World)}（本服缓存）"));
            if (ConditionCatalog.Find(hunt.en)?.Method is { Length: > 0 } method) lines.Add(new(method));
            var rules = CounterRules.All.Where(rule => rule.Territory == current.Territory).ToArray();
            if (counterService == null) lines.Add(new("本机计数服务未就绪。"));
            else if (rules.Length > 0)
            {
                lines.Add(new(assistPreferences.CountEvents ? "本机施工计数 · 45 分钟无活动后过期，可用 +1 或 −1 校正。" : "已关闭自动计数；可手动记录或到设置开启。"));
                foreach (var rule in rules)
                {
                    string goal = rule.Goal > 0 ? $" / {rule.Goal}" : "";
                    lines.Add(new($"{rule.Label}{(rule.Kind == CounterEventKind.Manual ? "（手动）" : "")}：{counterService.Get(current, rule.Key)}{goal}",
                        new AssistChoice("−1", () => AtAssistScope(current, () => counterService.Adjust(current, rule.Key, -1))),
                        new AssistChoice("+1", () => AtAssistScope(current, () => counterService.Adjust(current, rule.Key, 1)))));
                }
                bool confirming = resetConfirmScope == current && Environment.TickCount64 < resetConfirmUntil;
                lines.Add(new("开始新一轮施工时，可清零当前地点的计数。", new AssistChoice(confirming ? "确认清零" : "清零本轮", () => AtAssistScope(current, () =>
                {
                    if (resetConfirmScope == current && Environment.TickCount64 < resetConfirmUntil) { counterService.Reset(current); resetConfirmScope = null; }
                    else { resetConfirmScope = current; resetConfirmUntil = Environment.TickCount64 + 5000; }
                }))));
            }
            lines.Add(new("本次尝试结果 · 保存到本机", new AssistChoice("记录成功", () => AtAssistScope(current, () => RecordCurrentSpawnAttempt(true))),
                new AssistChoice("记录失败", () => AtAssistScope(current, () => RecordCurrentSpawnAttempt(false)))));
        }
        return new(title, assistTab, lines);
    }
}
