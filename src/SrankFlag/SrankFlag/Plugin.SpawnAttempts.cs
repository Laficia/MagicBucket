using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json;

namespace SrankFlag;

public sealed partial class Plugin
{
    private SpawnAttemptJournal? spawnAttemptJournal;
    private readonly AssistBearMap assistBearMap = new();
    private readonly Dictionary<SpawnLocation, NestSource.Map> nestMaps = new();
    private readonly Dictionary<string, JsonElement> sharedNestPointDocs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> nestPointFetchAt = new(StringComparer.Ordinal);
    private readonly Dictionary<SpawnLocation, long> pointScopeFetchAt = new();
    private DateTimeOffset nextNestMapRequest;
    private int nestMapGeneration;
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
        RequestPointMapData(location, hunt, false);
        return ResolveHuntMapPoints(location, hunt, DateTimeOffset.UtcNow, out _);
    }

    private string AssistMapStatus
    {
        get
        {
            if (CurrentSpawnLocation() is not { } location) return "等待角色落地。";
            string state = "暂无此服线的实时排点";
            if (HuntAtLocation(location) is { } hunt)
            {
                var points = ResolveHuntMapPoints(location, hunt, DateTimeOffset.UtcNow, out string source);
                if (source != "静态候选点") state = $"{source} · {points.Count(point => point.Kind == SpawnPointKind.Remaining)} 个可踩点";
            }
            if (assistBearMap.Pending == location) state += " · 正在同步熊站";
            return assistMapNotice is { } notice && notice.Key == location ? state + " · " + notice.Text : state;
        }
    }

    private void RequestAssistMapPoints()
    {
        if (CurrentSpawnLocation() is not { } location || HuntAtLocation(location) is not { } hunt) return;
        RequestPointMapData(location, hunt, true);
    }

    private void RequestShownHuntMapPoints(bool nestOnly = false)
    {
        if (VisiblePointMapRequestScope() is not { } location || (followPointMapLocation ? HuntAtLocation(location) : detailMapHunt) is not { } hunt)
        { Print("地图目标已变化，请在地图更新后重新选择。"); return; }
        historicalPointScope = null;
        if (nestOnly)
        {
            var dc = srankData?.dcs.FirstOrDefault(item => item.worlds.Contains(location.World, StringComparer.Ordinal))?.dc;
            if (dc == null) return;
            var now = DateTimeOffset.UtcNow;
            if (now < nextNestMapRequest) { Print("雀巢排点刚查询过，请稍后再试。"); return; }
            nextNestMapRequest = now.AddSeconds(10);
            assistMapNotice = (location, "正在读取雀巢排点…");
            RefreshHuntPointBoard();
            _ = FetchNestMap(location, hunt, dc, ++nestMapGeneration, cts.Token);
            return;
        }
        nestMapGeneration++;
        RequestPointMapData(location, hunt, true);
    }

    private async Task FetchNestMap(SpawnLocation location, HuntData hunt, string dc, int generation, CancellationToken token)
    {
        JsonDocument? document = null;
        try
        {
            document = await NestSource.Fetch(dc, token).ConfigureAwait(false);
            if (token.IsCancellationRequested) return;
            await framework.RunOnFrameworkThread(() =>
            {
                if (token.IsCancellationRequested || generation != nestMapGeneration || VisiblePointMapRequestScope() != location) return;
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (!NestSource.Current(document.RootElement, dc, now, out _))
                {
                    assistMapNotice = (location, "雀巢排点尚未更新");
                    RefreshHuntPointBoard();
                    return;
                }
                StoreSharedNestPoints(dc, document.RootElement, now);
                nestPointFetchAt[dc] = now;
                var newest = sharedNestPointDocs[dc];
                var available = new List<SpawnLocation>();
                foreach (uint line in NestSource.Lines(newest, dc, location, hunt.en, now))
                {
                    var scope = location with { Instance = line };
                    var report = NestSource.ParseMap(newest, dc, scope, hunt.en, hunt.map, NestKnownDeath(scope, hunt), now);
                    if (report == null) continue;
                    nestMaps[scope] = report;
                    available.Add(scope);
                }
                if (!followPointMapLocation && !selectedPointLine.HasValue && location.Instance == 0 && HuntLineOverride(hunt.en, location.World) <= 0 &&
                    available.Count > 0 && !available.Contains(location))
                {
                    location = available[0];
                }
                var row = available.Contains(location) ? nestMaps[location] : null;
                assistMapNotice = (location, row == null ? "雀巢暂无本服本线的当轮排点" : $"雀巢排点已读取 · {row.Points.Count} 个点位");
                RefreshHuntPointBoard();
            });
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            log.Debug(ex, "[魔法水桶] 雀巢排点查询未完成");
            await framework.RunOnFrameworkThread(() =>
            {
                if (generation != nestMapGeneration || VisiblePointMapRequestScope() != location) return;
                assistMapNotice = (location, "雀巢排点暂时无法读取");
                RefreshHuntPointBoard();
            });
        }
        catch (OperationCanceledException) { }
        finally { document?.Dispose(); }
    }

    private SpawnLocation? VisiblePointMapRequestScope() =>
        clientState.IsLoggedIn && !IsZoning() && huntPointMapOpen &&
        (!followPointMapLocation || pointMapOrigin == CurrentSpawnLocation()) ? shownPointLocation : null;

    private void RefreshPointViews()
    {
        nextAssistWindow = nextPointMapRefresh = 0;
        if (huntPointMapOpen) RefreshHuntPointBoard();
        InvalidateClassicMain();
        nativeHud?.ForceMainRefresh();
    }

    private void RequestPointMapData(SpawnLocation location, HuntData hunt, bool manual)
    {
        if (PointDatacenter(location.World) is not { } dc) return;
        MaybeStartPointsFetch(force: true);
        var now = DateTimeOffset.UtcNow;
        long seconds = now.ToUnixTimeSeconds();
        if (BestPointObservation(location, hunt.en) is { } row && IsCurrentBear(location, hunt, row, seconds))
        {
            if (manual) Print($"{location.World} · 当前轮次的熊站排点可用。");
            return;
        }
        if (!liveMaps.TryGetValue(hunt.en, out var geometry))
        {
            if (manual) Print("正在同步熊站地图，同时查询雀巢排点。");
            MaybeStartNestPoints(dc, seconds);
            return;
        }
        if (!manual && seconds - pointScopeFetchAt.GetValueOrDefault(location) < 120)
        {
            // A scope refresh can be pending while the shared Nest data is already usable.
            MaybeStartNestPoints(dc, seconds);
            return;
        }
        if (!assistBearMap.Begin(location, now, out string reason))
        {
            if (manual) Print(reason);
            else MaybeStartNestPoints(dc, seconds);
            return;
        }
        pointScopeFetchAt[location] = seconds;
        assistMapNotice = null;
        _ = FetchAssistMap(location, hunt, dc, geometry, cts.Token);
    }

    private void MaybeStartNestPoints(string dc, long now)
    {
        if (now - nestPointFetchAt.GetValueOrDefault(dc) < 120) return;
        nestPointFetchAt[dc] = now;
        _ = FetchSharedNestPoints(dc, cts.Token);
    }

    private async Task FetchSharedNestPoints(string dc, CancellationToken token)
    {
        try
        {
            using var document = await NestSource.Fetch(dc, token).ConfigureAwait(false);
            if (!token.IsCancellationRequested)
                await framework.RunOnFrameworkThread(() =>
                {
                    if (token.IsCancellationRequested) return;
                    if (StoreSharedNestPoints(dc, document.RootElement, DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
                        RefreshPointViews();
                });
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { log.Debug(ex, "[魔法水桶] 雀巢排点暂不可用"); }
    }

    private bool StoreSharedNestPoints(string dc, JsonElement data, long now)
    {
        if (!NestSource.Current(data, dc, now, out double observed) ||
            sharedNestPointDocs.TryGetValue(dc, out var prior) && NestSource.Current(prior, dc, now, out double previous) && previous >= observed)
            return false;
        sharedNestPointDocs[dc] = data.Clone();
        foreach (var scope in nestMaps.Keys.Where(scope => PointDatacenter(scope.World) == dc).ToArray())
            nestMaps.Remove(scope);
        return true;
    }

    private async Task FetchAssistMap(SpawnLocation location, HuntData hunt, string dc, LiveMap geometry, CancellationToken token)
    {
        TimeSpan retry = TimeSpan.Zero;
        string notice = "";
        PointMapObservation? observation = null;
        double cutoff = 0;
        try
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var response = await AssistBearMap.FetchSite(AssistMapClient.Value, location, hunt.en,
                    geometry.version, geometry.ids, token, dc).ConfigureAwait(false);
                (observation, retry, notice, cutoff, bool pending) = response;
                if (cutoff > 0)
                {
                    double currentCutoff = cutoff;
                    await framework.RunOnFrameworkThread(() =>
                    {
                        manualPointRounds[(location.World, hunt.en, location.Instance)] = (currentCutoff, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                    });
                }
                if (observation != null || !pending || retry > TimeSpan.Zero || attempt == 2) break;
                await framework.RunOnFrameworkThread(() => MaybeStartNestPoints(dc, DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
                await Task.Delay(TimeSpan.FromSeconds(attempt == 0 ? 5 : 10), token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception ex) { notice = "熊站排点暂不可用"; log.Debug(ex, "[魔法水桶] 熊站排点查询失败"); }
        if (token.IsCancellationRequested) return;
        await framework.RunOnFrameworkThread(() =>
        {
            if (token.IsCancellationRequested) return;
            var now = DateTimeOffset.UtcNow;
            assistBearMap.End(location, location, now, null, retry);
            if (observation != null && liveMaps.TryGetValue(hunt.en, out var currentMap) && currentMap.version == observation.Version)
                manualPointRows[(location.World, hunt.en, location.Instance)] = observation;
            if (BestPointObservation(location, hunt.en) is { } current && IsCurrentBear(location, hunt, current, now.ToUnixTimeSeconds()))
                assistBearMap.MarkSiteQuery(location, now);
            else MaybeStartNestPoints(dc, now.ToUnixTimeSeconds());
            assistMapNotice = (location, notice);
            RefreshPointViews();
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
