using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Lumina.Excel.Sheets;

namespace SrankFlag;

public sealed partial class Plugin
{
    private readonly Dictionary<uint, HuntMapTexture?> huntMapTextures = [];
    private bool huntPointMapOpen, followPointMapLocation;
    private HuntPointMapBoard? huntMapBoard;
    private SpawnLocation? shownPointLocation;
    private SpawnLocation? pointMapOrigin;
    private uint? selectedPointLine;
    private HuntData? detailMapHunt;
    private uint[] pointMapLines = [];
    private Dictionary<(string World, string Hunt, uint Line), PointMapObservation> pointMapObservations = [];
    private readonly Dictionary<(string World, string Hunt, uint Line), PointMapObservation> manualPointRows = [];
    private readonly Dictionary<(string World, string Hunt, uint Line), (double Cutoff, long Seen)> manualPointRounds = [];
    private SpawnLocation? historicalPointScope;
    private long nextPointMapTick;
    private long nextPointMapRefresh;

    private HuntMapTexture? GetHuntMapTexture(uint territory)
    {
        if (!huntMapTextures.TryGetValue(territory, out var texture))
            huntMapTextures[territory] = texture = HuntMapTexture.Resolve(dataManager, territory);
        return texture;
    }

    private void OpenCurrentHuntMap()
    {
        revealClassicPointMap = true;
        CancelPendingWindowClose();
        selectedPointLine = null;
        historicalPointScope = null;
        huntPointMapOpen = followPointMapLocation = true;
        SetCurrentHuntMap();
        nextPointMapTick = 0;
    }

    private void SetCurrentHuntMap()
    {
        var current = CurrentSpawnLocation();
        if (current != pointMapOrigin) { selectedPointLine = null; historicalPointScope = null; }
        pointMapOrigin = current;
        if (current is not { } location)
        {
            shownPointLocation = null;
            pointMapLines = [];
            huntMapBoard = new("等待角色落地", null, []);
            return;
        }
        var hunt = HuntAtLocation(location);
        if (hunt == null)
        {
            shownPointLocation = location;
            pointMapLines = [];
            huntMapBoard = new($"{location.World} · {TerritoryName(location.Territory)} · 当前地图没有 S 怪", null, []);
            return;
        }
        SetScopedHuntMap(location, hunt, true);
    }

    private void SetScopedHuntMap(SpawnLocation origin, HuntData hunt, bool current)
    {
        var now = DateTimeOffset.UtcNow;
        long seconds = now.ToUnixTimeSeconds();
        double death = PointMapLastDeath(origin.World, hunt);
        var lines = pointMapObservations.Concat(manualPointRows).Where(pair => pair.Key.World == origin.World && pair.Key.Hunt == hunt.en &&
            pair.Value.Observed <= seconds + 5 && seconds - pair.Value.Observed < 86400).Select(pair => pair.Key.Line)
            .Concat(assistBearMap.KnownLines(origin.World, origin.Territory, now))
            .Concat(nestMaps.Where(pair => pair.Key.World == origin.World && pair.Key.Territory == origin.Territory &&
                pair.Value.Current(seconds, NestKnownDeath(pair.Key, hunt))).Select(pair => pair.Key.Instance));
        if (current) lines = lines.Append(origin.Instance);
        if (selectedPointLine.HasValue) lines = lines.Append(selectedPointLine.Value);
        pointMapLines = lines.Distinct().Order().ToArray();
        uint line = selectedPointLine ?? (current ? origin.Instance : pointMapLines.FirstOrDefault());
        var location = origin with { Instance = line };
        shownPointLocation = location;
        var observation = BestPointObservation(location, hunt.en);
        bool canReview = observation?.Reviewable(seconds, death) == true;
        if (!canReview) historicalPointScope = null;
        bool showingHistory = canReview && historicalPointScope == location;
        var points = ResolveHuntMapPoints(location, hunt, now, out var source, showingHistory);
        string lineText = line > 0 ? $" · {line}线" : current || pointMapLines.Contains(0u) ? " · 无分线" : "";
        string status = source + (observation == null ? "" : $" · 主站观测 {DateTimeOffset.FromUnixTimeSeconds((long)observation.Observed).ToLocalTime():MM-dd HH:mm:ss}" +
            (observation.Current(seconds, death) ? $"（排除 {observation.Flags.Count}）" : "（已过期）"));
        if (assistBearMap.Find(location) is { } bear) status += $" · 熊站 {bear.At.ToLocalTime():HH:mm:ss}（{bear.Points.Count} 候选，无排除认证）";
        if (assistMapNotice is { } result && result.Key == location) status += " · " + result.Text;
        if (assistBearMap.Pending == location) status = "正在查询所选服线…" + " · " + status;
        if (source == "静态候选点" && observation == null && assistBearMap.Find(location) == null) status += " · 尚无此服线有效排点，可手动获取";
        huntMapBoard = new($"{location.World} · {hunt.map}{lineText} · {hunt.cn}（{source}）",
            GetHuntMapTexture(origin.Territory), points, pointMapLines.Length > 1 ? "切换分线" : null,
            status, canReview ? (showingHistory ? "返回当前排点" : "查看历史排点") : null);
    }

    private PointMapObservation? BestPointObservation(SpawnLocation location, string hunt)
    {
        if (!liveMaps.TryGetValue(hunt, out var geometry)) return null;
        var key = (location.World, hunt, location.Instance);
        var bulk = pointMapObservations.GetValueOrDefault(key);
        var single = manualPointRows.GetValueOrDefault(key);
        if (single?.Version != geometry.version) single = null;
        if (manualPointRounds.TryGetValue(key, out var round))
        {
            if (bulk != null && !SpawnMapPoints.MatchesCutoff(bulk, round.Cutoff, round.Seen)) bulk = null;
            if (single != null && !SpawnMapPoints.MatchesCutoff(single, round.Cutoff, round.Seen)) single = null;
        }
        return single != null && (bulk == null || single.Observed >= bulk.Observed) ? single : bulk;
    }

    private void ToggleHuntMapHistory()
    {
        if (VisiblePointMapRequestScope() is not { } location) return;
        historicalPointScope = historicalPointScope == location ? null : location;
        RefreshHuntPointBoard();
    }

    private double PointMapLastDeath(string world, HuntData hunt) =>
        srankData?.dcs.FirstOrDefault(dc => dc.worlds.Contains(world, StringComparer.Ordinal))?.hunts.FirstOrDefault(row => row.en == hunt.en)
            ?.worlds.FirstOrDefault(row => row.world == world)?.lastDeath ?? 0;

    private double NestKnownDeath(SpawnLocation location, HuntData hunt) => location.Instance == 0
        ? PointMapLastDeath(location.World, hunt) : BestPointObservation(location, hunt.en)?.Death ?? 0;

    private IReadOnlyList<SpawnMapPoint> ResolveHuntMapPoints(SpawnLocation location, HuntData hunt, DateTimeOffset now, out string source, bool history = false)
    {
        double death = PointMapLastDeath(location.World, hunt);
        long seconds = now.ToUnixTimeSeconds();
        if (!history && nestMaps.TryGetValue(location, out var nest) && nest.Current(seconds, NestKnownDeath(location, hunt)))
        {
            source = "雀巢排点";
            return nest.Points;
        }
        if (BestPointObservation(location, hunt.en) is { } observed
            && (observed.Current(seconds, death) || history && observed.Reviewable(seconds, death))
            && liveMaps.TryGetValue(hunt.en, out var live))
        {
            var explicitMap = SpawnMapPoints.Build(location, hunt.map, live.ids, live.pts, live.bmob, observed.Flags);
            if (explicitMap.Count != 0) { source = history ? "历史排点" : "已同步排点"; return explicitMap; }
        }
        IReadOnlyList<SpawnMapPoint> seed = srankData?.points.TryGetValue(hunt.en, out var geometry) == true
            ? SpawnMapPoints.BuildStatic(location, hunt.en, hunt.map, geometry.ids, geometry.pts, geometry.bm) : [];
        if (assistBearMap.Find(location) is { Points.Count: > 0 } bear &&
            SpawnMapPoints.Fresh(bear.At.ToUnixTimeSeconds(), seconds, death, 120))
        {
            source = "熊站手动排点";
            return SpawnMapPoints.MergeBear(location, seed, bear.Points);
        }
        source = "静态候选点";
        return seed;
    }

    private void CycleHuntPointMapLine()
    {
        if (shownPointLocation is not { } shown || pointMapLines.Length < 2) return;
        if (followPointMapLocation && pointMapOrigin != CurrentSpawnLocation()) { SetCurrentHuntMap(); return; }
        selectedPointLine = pointMapLines[(Array.IndexOf(pointMapLines, shown.Instance) + 1) % pointMapLines.Length];
        historicalPointScope = null;
        RefreshHuntPointBoard();
    }

    private void RefreshHuntPointBoard()
    {
        if (followPointMapLocation) SetCurrentHuntMap();
        else if (pointMapOrigin is { } origin && detailMapHunt is { } hunt) SetScopedHuntMap(origin, hunt, false);
    }

    private void OpenHuntDetailMap(string en, string world)
    {
        var hunt = srankData?.data?.hunts.FirstOrDefault(row => row.en == en);
        if (hunt == null || srankData == null) return;
        if (CurrentSpawnLocation() is { } current && current.World == world && HuntAtLocation(current)?.en == en)
        {
            OpenCurrentHuntMap();
            return;
        }

        uint territory = 0;
        foreach (var row in dataManager.GetExcelSheet<TerritoryType>())
        {
            if (row.Map.RowId == 0 || row.NotoriousMonsterTerritory.RowId == 0 ||
                row.PlaceName.ValueNullable?.Name.ExtractText() != hunt.map) continue;
            territory = row.RowId;
            break;
        }
        if (territory == 0) { Print("找不到对应的狩猎地图：" + hunt.map); return; }
        var location = new SpawnLocation(world, territory, 0);
        revealClassicPointMap = true;
        CancelPendingWindowClose();
        pointMapOrigin = location;
        selectedPointLine = null;
        historicalPointScope = null;
        detailMapHunt = hunt;
        followPointMapLocation = false;
        huntPointMapOpen = true;
        SetScopedHuntMap(location, hunt, false);
        nextPointMapTick = 0;
    }

    private void FlagHuntMapMarker(SpawnMapPoint point)
    {
        if (huntMapBoard?.Texture is not { } texture || !huntMapBoard.Points.Contains(point)) return;
        if (followPointMapLocation && CurrentSpawnLocation() != pointMapOrigin)
        {
            Print("地点已变化，请在地图更新后重新选择。");
            return;
        }
        gameGui.OpenMapWithMapLink(new MapLinkPayload(point.Territory, texture.MapId, point.X, point.Y));
    }

    private void ClearHuntPointMap()
    {
        ResetClassicHuntPointMap();
        huntPointMapOpen = followPointMapLocation = false;
        huntMapBoard = null;
        shownPointLocation = null;
        pointMapOrigin = null;
        selectedPointLine = null;
        detailMapHunt = null;
        historicalPointScope = null;
        pointMapLines = [];
        nextPointMapTick = 0;
    }

    private void TickHuntPointMapWindow()
    {
        long now = Environment.TickCount64;
        if (now < nextPointMapTick) return;
        nextPointMapTick = now + 250;
        if (huntPointMapOpen && (now >= nextPointMapRefresh || (followPointMapLocation && pointMapOrigin != CurrentSpawnLocation())))
        {
            nextPointMapRefresh = now + 2000;
            RefreshHuntPointBoard();
        }
        if (ClassicUi) return;
        nativeHud?.TickHuntPointMap(huntMapBoard: huntPointMapOpen ? huntMapBoard : null, huntMapTextureProvider, FlagHuntMapMarker,
            () => QueueNativeWindowClose(ClearHuntPointMap), cycleLine: CycleHuntPointMapLine,
            refreshPoints: () => RequestShownHuntMapPoints(), refreshNest: () => RequestShownHuntMapPoints(nestOnly: true), toggleHistory: ToggleHuntMapHistory);
    }
}
