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
    private readonly Dictionary<RelayScope, SpawnRelayRound> sharedCounts = [];
    private readonly Queue<string> assistBroadcasts = new();
    private long relayConnection;
    private int relayResetPending;
    private string relayIdentity = "";
    private SpawnRelayRound? confirmAttempt;
    private bool confirmFailed;
    private long confirmUntil, lastSentAttempt;

    private bool HasOriginalHelper() => assistRelay.OriginalHelperLoaded;

    private void OnAssistPluginsChanged(IActivePluginsChangedEventArgs _) => RefreshAssistRelayAvailability();

    private void RefreshAssistRelayAvailability()
    {
        bool loaded = pi.InstalledPlugins.Any(plugin =>
            plugin.IsLoaded && string.Equals(plugin.InternalName, "RankSSpawnHelper", StringComparison.OrdinalIgnoreCase));
        // The plugin event can run off the framework thread. Cancel the socket and
        // outgoing queue now; clear framework-owned row data on its next tick.
        if (assistRelay.SetOriginalHelperLoaded(loaded) && loaded) Interlocked.Exchange(ref relayResetPending, 1);
    }

    private bool CanSendAssistRelay() => assistPreferences.Share && !HasOriginalHelper()
        && clientState.IsLoggedIn && SyncRelayConnection();

    private bool SyncRelayConnection()
    {
        long current = assistRelay.ConnectionId;
        if (current != relayConnection)
        {
            relayConnection = current;
            sharedCounts.Clear();
            confirmAttempt = null;
        }
        return current != 0;
    }

    private void StopAssistRelay()
    {
        assistRelay.Stop();
        SyncRelayConnection();
        assistBroadcasts.Clear();
        relayIdentity = "";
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
        if (!SyncRelayConnection()) return;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var (key, round) in sharedCounts)
            if (now - round.Seen >= SpawnRelayProtocol.IdleSeconds) sharedCounts.Remove(key);
        for (int index = 0; index < 32 && assistRelay.TryRead(out var update); index++)
        {
            if (update.Type == "Counter") SaveSharedCounts(update.Scope, update.Counter, update.Time, now);
            else if (update.Type == "TrackerList")
            {
                foreach (var row in update.TrackerData)
                    if (row.LastUpdateTime > now - SpawnRelayProtocol.IdleSeconds) SaveSharedCounts(row.Scope, row.CounterData, 0, Math.Min(now, row.LastUpdateTime));
            }
            else if (update.Type is "ggnore" or "Attempt")
            {
                sharedCounts.Remove(update.Scope);
                string world = dataManager.GetExcelSheet<World>().GetRowOrDefault(update.WorldId)?.Name.ExtractText() ?? update.WorldId.ToString();
                string line = $"{world} · {TerritoryName(update.TerritoryId)}{(update.InstanceId > 0 ? $" {update.InstanceId}线" : "")}：{(update.Failed ? "尝试失败" : "触发成功")}";
                if (assistBroadcasts.Count >= 10) assistBroadcasts.Dequeue();
                assistBroadcasts.Enqueue(line);
                if (CurrentAssistScope()?.World == world) Print("[水桶联机] " + line);
            }
        }
    }

    private void SaveSharedCounts(RelayScope key, IReadOnlyDictionary<uint, int> data, long start, long seen)
    {
        if (!sharedCounts.TryGetValue(key, out var previous) && sharedCounts.Count >= 256) return;
        var round = SpawnRelayRound.Merge(previous, key.TerritoryId, data, start, seen);
        if (round != null && round != previous) sharedCounts[key] = round;
    }

    private RelayScope? CurrentRelayScope()
    {
        if (CurrentAssistScope() is not { } here || objectTable.LocalPlayer is not { } player || player.CurrentWorld.RowId == 0) return null;
        return new(player.CurrentWorld.RowId, here.Territory, (uint)here.Instance);
    }

    private void OnAssistObserved(CounterScope local, TriggerCounterRule rule, ILogMessageEntity? actor, bool personalDiscard)
    {
        if (!CanSendAssistRelay() || local != CurrentAssistScope()
            || objectTable.LocalPlayer is not { } player || player.CurrentWorld.RowId == 0) return;
        if (!personalDiscard && (actor is not { IsPlayer: true } || actor.HomeWorldId != player.HomeWorld.RowId ||
                                 actor.Name.ExtractText() != player.Name.TextValue)) return;
        assistRelay.TryCount(player.CurrentWorld.RowId, local.Territory, (uint)local.Instance, rule.Subject,
            rule.Kind != CounterEventKind.Kill, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }

    private void SubmitSharedAttempt(RelayScope scope, SpawnRelayRound round, bool failed)
    {
        long now = Environment.TickCount64;
        if (!CanSendAssistRelay() || CurrentRelayScope() != scope || sharedCounts.GetValueOrDefault(scope) != round) return;
        if (lastSentAttempt != 0 && now - lastSentAttempt < 30000) { Print("刚刚已提交，请等待服务端更新。"); return; }
        nextAssistWindow = 0;
        if (confirmAttempt != round || confirmFailed != failed || now >= confirmUntil)
        {
            confirmAttempt = round; confirmFailed = failed; confirmUntil = now + 5000;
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
        foreach (var (key, value) in sharedCounts)
        {
            if (key.WorldId != scope.WorldId) continue;
            string parts = string.Join("、", value.Counts.Select(pair =>
                $"{SpawnRelayRound.Labels[(key.TerritoryId, pair.Key)]} {pair.Value}"));
            lines.Add(new($"{TerritoryName(key.TerritoryId)}{(key.InstanceId > 0 ? $" {key.InstanceId}线" : "")} · {parts}"));
        }
        if (sharedCounts.TryGetValue(scope, out var round))
        {
            bool pending = confirmAttempt == round && Environment.TickCount64 < confirmUntil;
            lines.Add(new("上报当前服务器、地图和分线的尝试结果。", new AssistChoice(pending && !confirmFailed ? "确认上报成功" : "上报成功", () => SubmitSharedAttempt(scope, round, false)),
                new AssistChoice(pending && confirmFailed ? "确认上报失败" : "上报失败", () => SubmitSharedAttempt(scope, round, true))));
        }
        else lines.Add(new("当前地点尚无共享计数，有计数后可上报尝试结果。"));
        foreach (var message in assistBroadcasts.Reverse()) lines.Add(new(message));
    }
}
