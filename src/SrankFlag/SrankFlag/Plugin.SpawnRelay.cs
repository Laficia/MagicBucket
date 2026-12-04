using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Dalamud.Game.Chat;
using Dalamud.Plugin;
using Lumina.Excel.Sheets;

namespace SrankFlag;

public sealed partial class Plugin
{
    private readonly SpawnRelayClient assistRelay = new();
    private readonly Dictionary<RelayScope, (Dictionary<uint, int> Counts, long Start, long Seen)> sharedCounts = [];
    private readonly Dictionary<RelayScope, (long Start, long Last)> ownRelayStarts = [];
    private readonly Queue<string> assistBroadcasts = new();
    private bool relayWasConnected;
    private int relayResetPending;
    private string relayIdentity = "";
    private RelayScope? confirmAttempt;
    private bool confirmFailed;
    private long confirmUntil, lastSentAttempt;

    private bool HasOriginalHelper() => assistRelay.OriginalHelperLoaded;

    private void OnAssistPluginsChanged(IActivePluginsChangedEventArgs _) => RefreshAssistRelayAvailability();

    private void RefreshAssistRelayAvailability()
    {
        bool loaded = pi.InstalledPlugins.Any(plugin =>
            plugin.IsLoaded && string.Equals(plugin.InternalName, "RankSSpawnHelper", StringComparison.OrdinalIgnoreCase));
        if (loaded && !HasOriginalHelper()) Interlocked.Exchange(ref relayResetPending, 1);
        // The plugin event can run off the framework thread. Cancel the socket and
        // outgoing queue now; clear framework-owned row data on its next tick.
        assistRelay.SetOriginalHelperLoaded(loaded);
    }

    private bool CanSendAssistRelay() => assistPreferences.Share && !HasOriginalHelper()
        && clientState.IsLoggedIn && assistRelay.IsConnected;

    private void StopAssistRelay()
    {
        assistRelay.Stop();
        sharedCounts.Clear();
        ownRelayStarts.Clear();
        assistBroadcasts.Clear();
        relayIdentity = "";
        relayWasConnected = false;
        confirmAttempt = null;
    }

    private void TickAssistRelay()
    {
        if (Interlocked.Exchange(ref relayResetPending, 0) != 0) StopAssistRelay();
        if (HasOriginalHelper() || !assistPreferences.Share || !clientState.IsLoggedIn)
        {
            if (relayIdentity.Length > 0) StopAssistRelay();
            return;
        }
        var player = objectTable.LocalPlayer;
        if (IsZoning() || player == null || player.HomeWorld.ValueNullable is not { } home) return;
        string identity = player.Name.TextValue + "@" + home.Name.ExtractText();
        if (identity != relayIdentity)
        {
            StopAssistRelay();
            relayIdentity = identity;
            assistRelay.Start(identity);
        }
        if (!assistRelay.IsConnected && relayWasConnected)
        {
            sharedCounts.Clear(); ownRelayStarts.Clear(); confirmAttempt = null;
        }
        relayWasConnected = assistRelay.IsConnected;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var key in sharedCounts.Where(pair => now - pair.Value.Seen > 2700).Select(pair => pair.Key).ToArray()) sharedCounts.Remove(key);
        foreach (var key in ownRelayStarts.Where(pair => now - pair.Value.Last > 2700).Select(pair => pair.Key).ToArray()) ownRelayStarts.Remove(key);
        for (int index = 0; index < 32 && assistRelay.TryRead(out var update); index++)
        {
            if (update.Type == "Counter") SaveSharedCounts(update.Scope, update.Counter, update.Time, now);
            else if (update.Type == "TrackerList")
            {
                foreach (var row in update.TrackerData)
                    if (row.LastUpdateTime > now - 2700) SaveSharedCounts(row.Scope, row.CounterData, 0, Math.Min(now, row.LastUpdateTime));
            }
            else if (update.Type is "ggnore" or "Attempt")
            {
                sharedCounts.Remove(update.Scope);
                ownRelayStarts.Remove(update.Scope);
                string world = dataManager.GetExcelSheet<World>().GetRowOrDefault(update.WorldId)?.Name.ExtractText() ?? update.WorldId.ToString();
                string line = $"{world} · {TerritoryName(update.TerritoryId)}{(update.InstanceId > 0 ? $" {update.InstanceId}线" : "")}：{(update.Failed ? "尝试失败" : "触发成功")}";
                if (!assistBroadcasts.TryPeek(out _) || assistBroadcasts.Last() != line)
                {
                    if (assistBroadcasts.Count >= 10) assistBroadcasts.Dequeue();
                    assistBroadcasts.Enqueue(line);
                    if (CurrentAssistScope()?.World == world) Print("[水桶联机] " + line);
                }
            }
        }
    }

    private void SaveSharedCounts(RelayScope key, IReadOnlyDictionary<uint, int> data, long start, long seen)
    {
        if (!SpawnRelayProtocol.SupportsAttempt(key.TerritoryId)) return;
        bool existing = sharedCounts.TryGetValue(key, out var value);
        if (existing && start > 0 && value.Start > start) return;
        if (!existing || (start > 0 && value.Start > 0 && start != value.Start))
        {
            if (sharedCounts.Count >= 256 && !sharedCounts.ContainsKey(key)) return;
            value = (new(), start, seen);
        }
        foreach (var pair in data)
            if (pair.Value >= 0 && CounterRules.All.Any(rule => rule.Territory == key.TerritoryId && rule.Subject == pair.Key))
                value.Counts[pair.Key] = Math.Max(value.Counts.GetValueOrDefault(pair.Key), pair.Value);
        if (value.Counts.Count > 0) sharedCounts[key] = (value.Counts, start > 0 ? start : value.Start, Math.Max(seen, value.Seen));
    }

    private RelayScope? CurrentRelayScope()
    {
        if (CurrentAssistScope() is not { } here || objectTable.LocalPlayer is not { } player || player.CurrentWorld.RowId == 0) return null;
        return new(player.CurrentWorld.RowId, here.Territory, (uint)here.Instance);
    }

    private void OnAssistObserved(CounterScope local, TriggerCounterRule rule, ILogMessageEntity? actor, bool personalDiscard)
    {
        if (!CanSendAssistRelay() || local != CurrentAssistScope()
            || CurrentRelayScope() is not { } place || objectTable.LocalPlayer is not { } player) return;
        if (!personalDiscard && (actor is not { IsPlayer: true } || actor.HomeWorldId != player.HomeWorld.RowId ||
                                 actor.Name.ExtractText() != player.Name.TextValue)) return;
        bool item = rule.Kind != CounterEventKind.Kill;
        if (!SpawnRelayProtocol.SupportsCounter(place.TerritoryId, rule.Subject, item)) return;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long start = ownRelayStarts.TryGetValue(place, out var previous) && now - previous.Last < 2700 ? previous.Start : now;
        if (assistRelay.TryCount(place.WorldId, place.TerritoryId, place.InstanceId, rule.Subject, item, start))
            ownRelayStarts[place] = (start, now);
    }

    private void SubmitSharedAttempt(RelayScope scope, bool failed)
    {
        long now = Environment.TickCount64;
        if (!CanSendAssistRelay() || CurrentRelayScope() != scope || !sharedCounts.ContainsKey(scope)) return;
        if (lastSentAttempt != 0 && now - lastSentAttempt < 30000) { Print("刚刚已提交，请等待服务端更新。"); return; }
        nextAssistWindow = 0;
        if (confirmAttempt != scope || confirmFailed != failed || now >= confirmUntil)
        {
            confirmAttempt = scope; confirmFailed = failed; confirmUntil = now + 5000;
            return;
        }
        confirmAttempt = null;
        if (assistRelay.TryAttempt(scope.WorldId, scope.TerritoryId, scope.InstanceId, failed))
        {
            lastSentAttempt = now;
            Print("已加入水桶发送队列，等待联机服务确认。");
        }
        else Print("当前无法发送，未上报。");
    }

    private void BuildRelayLines(List<AssistLine> lines)
    {
        if (HasOriginalHelper())
        {
            lines.Add(new("水桶联机已暂停（原版助手已加载）"));
            return;
        }
        string status = !assistPreferences.Share ? "已关闭" : relayIdentity.Length == 0 ? "等待角色和原服信息" : assistRelay.Status;
        lines.Add(new("水桶联机 · " + status, new AssistChoice(assistPreferences.Share ? "关闭水桶联机" : "开启水桶联机", () =>
        {
            if (!HasOriginalHelper()) SetAssistPreferences(assistPreferences with { Share = !assistPreferences.Share });
        })));
        lines.Add(new("水桶通过 nuko.me 共享角色名及原服、施工服务器、地图、分线和本人新增的施工计数。"));
        if (!CanSendAssistRelay() || CurrentRelayScope() is not { } scope) return;
        lines.Add(new("查看当前服务器共享施工进度。", new AssistChoice("获取共享计数", () =>
        {
            if (CanSendAssistRelay() && CurrentRelayScope() == scope)
                Print(assistRelay.TryQuery([CurrentWorldName()]) ? "已请求本服共享计数。" : "查询未发送，请稍后重试（间隔 30 秒）。");
        })));
        foreach (var entry in sharedCounts.Where(pair => pair.Key.WorldId == scope.WorldId))
        {
            string parts = string.Join("、", entry.Value.Counts.Select(pair =>
                $"{CounterRules.All.FirstOrDefault(rule => rule.Territory == entry.Key.TerritoryId && rule.Subject == pair.Key)?.Label ?? pair.Key.ToString()} {pair.Value}"));
            lines.Add(new($"{TerritoryName(entry.Key.TerritoryId)}{(entry.Key.InstanceId > 0 ? $" {entry.Key.InstanceId}线" : "")} · {parts}"));
        }
        if (sharedCounts.ContainsKey(scope))
        {
            bool pending = confirmAttempt == scope && Environment.TickCount64 < confirmUntil;
            lines.Add(new("上报当前服务器、地图和分线的尝试结果。", new AssistChoice(pending && !confirmFailed ? "确认上报成功" : "上报成功", () => SubmitSharedAttempt(scope, false)),
                new AssistChoice(pending && confirmFailed ? "确认上报失败" : "上报失败", () => SubmitSharedAttempt(scope, true))));
        }
        else lines.Add(new("当前地点尚无共享计数，有计数后可上报尝试结果。"));
        foreach (var message in assistBroadcasts.Reverse()) lines.Add(new(message));
    }
}
