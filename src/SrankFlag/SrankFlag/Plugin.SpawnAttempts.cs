using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace SrankFlag;

public sealed partial class Plugin
{
    private SpawnAttemptJournal? spawnAttemptJournal;
    private readonly AssistBearMap assistBearMap = new();
    private static readonly Lazy<HttpClient> AssistMapClient = new(() => new HttpClient(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = TimeSpan.FromSeconds(5), MaxResponseContentBufferSize = 65536 });
    private (SpawnLocation Key, string Text)? assistMapNotice;
    private SpawnAttemptJournal SpawnAttempts => spawnAttemptJournal ??= new SpawnAttemptJournal(
        pi.GetPluginConfigDirectory(), message => log.Warning("[魔法水桶] " + message));

    private SpawnLocation? CurrentSpawnLocation()
    {
        if (!clientState.IsLoggedIn || IsZoning()) return null;
        string world = CurrentWorldName();
        uint territory = clientState.TerritoryType;
        return string.IsNullOrWhiteSpace(world) || territory == 0 ? null : new(world, territory, clientState.Instance);
    }

    private HuntData? HuntAtLocation(SpawnLocation location)
    {
        string map = Normalize(TerritoryName(location.Territory));
        return srankData?.data?.hunts.FirstOrDefault(hunt => Normalize(hunt.map) == map);
    }

    private void RecordCurrentSpawnAttempt(bool success)
    {
        if (CurrentSpawnLocation() is not { } location || HuntAtLocation(location) is not { } hunt)
        {
            Print("未记录：请在角色落地后，在对应 S 怪的野外地图记录尝试。");
            return;
        }
        try
        {
            SpawnAttempts.Add(new(DateTimeOffset.UtcNow, location.World, location.Territory, location.Instance, hunt.map, hunt.cn, success));
            string instance = location.Instance == 0 ? "" : $" · {location.Instance} 线";
            Print($"已在本机记录：{location.World} · {hunt.map}{instance} · {hunt.cn} · {(success ? "成功" : "失败")}");
        }
        catch (Exception ex) { log.Warning(ex, "[魔法水桶] 尝试历史写入失败"); Print("本次尝试未保存：" + ex.Message); }
    }

    private IReadOnlyList<SpawnAttemptRecord> QuerySpawnAttempts(bool currentOnly, int limit = 20)
    {
        if (!currentOnly) return SpawnAttempts.Query(limit: limit);
        return CurrentSpawnLocation() is { } location ? SpawnAttempts.Query(location, limit) : [];
    }

    private IReadOnlyList<SpawnMapPoint> CurrentSpawnMapPoints()
    {
        if (CurrentSpawnLocation() is not { } location || HuntAtLocation(location) is not { } hunt) return [];
        return ResolveHuntMapPoints(location, hunt, DateTimeOffset.UtcNow, out _);
    }

    private string AssistMapStatus
    {
        get
        {
            if (CurrentSpawnLocation() is not { } location) return "等待角色落地。";
            if (assistBearMap.Pending == location) return "正在获取本服本线熊站排点…";
            string cache = assistBearMap.Find(location) is { } snapshot
                ? $"熊站缓存 {snapshot.At.ToLocalTime():HH:mm:ss} · {snapshot.Points.Count} 个候选点"
                : "尚未手动获取本服本线的熊站排点";
            return assistMapNotice is { } notice && notice.Key == location ? cache + " · " + notice.Text : cache;
        }
    }

    private void RequestAssistMapPoints()
    {
        if (CurrentSpawnLocation() is not { } location || HuntAtLocation(location) is not { } hunt) return;
        RequestPointMapData(location, hunt, false);
    }

    private void RequestShownHuntMapPoints()
    {
        if (VisiblePointMapRequestScope() is not { } location || (followPointMapLocation ? HuntAtLocation(location) : detailMapHunt) is not { } hunt)
        { Print("地图目标已变化，请在地图更新后重新选择。"); return; }
        historicalPointScope = null;
        RequestPointMapData(location, hunt, true);
    }

    private SpawnLocation? VisiblePointMapRequestScope() =>
        clientState.IsLoggedIn && !IsZoning() && huntPointMapOpen &&
        (!followPointMapLocation || pointMapOrigin == CurrentSpawnLocation()) ? shownPointLocation : null;

    private void RequestPointMapData(SpawnLocation location, HuntData hunt, bool board)
    {
        if (!assistBearMap.Begin(location, DateTimeOffset.UtcNow, out string reason)) { Print(reason); return; }
        assistMapNotice = null;
        nextAssistWindow = nextPointMapRefresh = 0;
        bool mainSite = MainSiteWorld(location.World);
        liveMaps.TryGetValue(hunt.en, out var geometry);
        _ = FetchAssistMap(location, hunt.map, hunt.en, board, mainSite, geometry, PointMapLastDeath(location.World, hunt), cts.Token);
    }

    private async Task FetchAssistMap(SpawnLocation location, string map, string hunt, bool board, bool mainSite, LiveMap? geometry, double knownDeath, CancellationToken token)
    {
        IReadOnlyList<SpawnMapPoint>? points = null;
        PointMapObservation? observation = null;
        TimeSpan retry = TimeSpan.Zero;
        string failure = "", notice = "";
        double reportedCutoff = 0;
        bool fresh = false;
        try
        {
            if (mainSite)
            {
                try
                {
                    (observation, retry, notice, reportedCutoff) = await AssistBearMap.FetchSite(AssistMapClient.Value, location, hunt, geometry?.version ?? -1, geometry?.ids ?? [], token).ConfigureAwait(false);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                { notice = "主站暂不可用"; log.Debug(ex, "[魔法水桶] 主站单图查询未完成"); }
                fresh = observation?.Current(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), knownDeath) == true;
                if (retry > TimeSpan.Zero) failure = notice;
            }
            if (!fresh && failure.Length == 0 && !token.IsCancellationRequested)
            {
                bool stillWanted = !mainSite || await framework.RunOnFrameworkThread(() =>
                    (board ? VisiblePointMapRequestScope() : CurrentSpawnLocation()) == location);
                if (stillWanted)
                {
                    (points, retry) = await AssistBearMap.Fetch(AssistMapClient.Value, location, map, hunt, token).ConfigureAwait(false);
                    if (points == null) failure = "熊站暂时限流或不可用";
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception ex) { failure = "获取失败，请稍后手动重试"; log.Warning(ex, "[魔法水桶] 手动排点失败"); }
        if (token.IsCancellationRequested) return;
        await framework.RunOnFrameworkThread(() =>
        {
            if (token.IsCancellationRequested) return;
            var current = board ? VisiblePointMapRequestScope() : CurrentSpawnLocation();
            var now = DateTimeOffset.UtcNow;
            assistBearMap.End(location, current, now, points, retry);
            if (current != location) return;
            if (reportedCutoff > 0) manualPointRounds[(location.World, hunt, location.Instance)] = (reportedCutoff, now.ToUnixTimeSeconds());
            if (observation != null && liveMaps.TryGetValue(hunt, out var currentMap) && currentMap.version == observation.Version)
                manualPointRows[(location.World, hunt, location.Instance)] = observation;
            if (fresh && (HuntAtLocation(location) is not { } currentHunt || currentHunt.en != hunt ||
                BestPointObservation(location, hunt)?.Current(now.ToUnixTimeSeconds(), PointMapLastDeath(location.World, currentHunt)) != true))
            { fresh = false; failure = "查询期间地图版本或轮次已变，未采用旧排点"; }
            if (fresh) assistBearMap.MarkSiteQuery(location, now);
            string target = $"{location.World} · {map}" + (location.Instance > 0 ? $" · {location.Instance}线" : "");
            string result = failure.Length > 0 ? failure + (retry > TimeSpan.Zero ? $"，请在 {Math.Ceiling(retry.TotalSeconds)} 秒后再试" : "") :
                fresh ? $"主站逐点排除数据刷新完毕（{observation!.Flags.Count} 个排除）" :
                $"{(notice.Length > 0 ? notice + "；" : "")}熊站刷新完毕 · {points?.Count ?? 0} 个候选，未提供逐点排除认证";
            assistMapNotice = (location, $"{now.ToLocalTime():HH:mm:ss} · {result}");
            Print($"{target}：{result}");
            if (huntPointMapOpen) RefreshHuntPointBoard();
            nextAssistWindow = 0;
        });
    }

    private void FlagCurrentSpawnPoint(SpawnMapPoint point)
    {
        if (CurrentSpawnLocation() != new SpawnLocation(point.World, point.Territory, point.Instance))
        {
            Print("地点已改变，请重新选择当前地图的点位。");
            return;
        }
        var result = Flag(point.Map, point.X, point.Y);
        if (!result.Ok) Print(result.Message);
    }
}
