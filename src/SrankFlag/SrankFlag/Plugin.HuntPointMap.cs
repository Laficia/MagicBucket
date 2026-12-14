using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Lumina.Excel.Sheets;

namespace SrankFlag;

public sealed partial class Plugin
{
    private readonly Dictionary<uint, HuntMapTexture?> huntMapTextures = [];
    private readonly Dictionary<string, uint> huntPointTerritories = new(StringComparer.Ordinal);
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
        var lines = KnownPointLines(origin, hunt, seconds);
        if (current) lines = lines.Append(origin.Instance);
        if (!current && HuntLineOverride(hunt.en, origin.World) is > 0 and <= 9) lines = lines.Append((uint)HuntLineOverride(hunt.en, origin.World));
        if (selectedPointLine.HasValue) lines = lines.Append(selectedPointLine.Value);
        pointMapLines = lines.Distinct().Order().ToArray();
        uint line = selectedPointLine ?? (current ? origin.Instance : PreferredPointScope(hunt, origin.World)?.Instance ?? 0);
        var location = origin with { Instance = line };
        shownPointLocation = location;
        var (observation, currentBear, _) = PointMapData(location, hunt, seconds);
        bool canReview = !currentBear && observation?.Reviewable(seconds, ScopedPointDeath(location, hunt, seconds)) == true;
        if (!canReview) historicalPointScope = null;
        bool showingHistory = canReview && historicalPointScope == location;
        var points = ResolveHuntMapPoints(location, hunt, now, out var source, showingHistory);
        string lineText = line > 0 ? $" · {line}线" : current || pointMapLines.Contains(0u) ? " · 无分线" : "";
        string status = source + (observation == null ? "" : $" · 主站观测 {DateTimeOffset.FromUnixTimeSeconds((long)observation.Observed).ToLocalTime():MM-dd HH:mm:ss}" +
            (currentBear ? $"（排除 {points.Count(point => point.Kind == SpawnPointKind.Excluded)}）" : "（待核验）"));
        if (assistMapNotice is { } result && result.Key == location) status += " · " + result.Text;
        if (assistBearMap.Pending == location) status = "正在查询所选服线…" + " · " + status;
        if (source == "静态候选点") status += " · 暂无此服线的实时排点";
        huntMapBoard = new($"{location.World} · {hunt.map}{lineText} · {hunt.cn}（{source}）",
            GetHuntMapTexture(origin.Territory), points, pointMapLines.Length > 1 ? "切换分线" : null,
            status, canReview ? (showingHistory ? "返回当前排点" : "查看历史排点") : null);
        if (!showingHistory) RequestPointMapData(location, hunt, false);
    }

    private SpawnMapPoints.Round? CurrentPointRound(SpawnLocation location, HuntData hunt, long now) =>
        SpawnMapPoints.Fresh(pointsUpdatedAt, now, 0, 600) && PointDatacenter(location.World) is { } dc
            ? SpawnMapPoints.ReadRound(pointRoundTimers, location.World, dc, hunt.en, Math.Max(1u, location.Instance), now)
            : null;

    private (PointMapObservation? Bear, bool Current, NestSource.Map? Nest) PointMapData(SpawnLocation location, HuntData hunt, long now)
    {
        liveMaps.TryGetValue(hunt.en, out var geometry);
        var key = (location.World, hunt.en, location.Instance);
        var bulk = pointMapObservations.GetValueOrDefault(key);
        var single = manualPointRows.GetValueOrDefault(key);
        if (single?.Version != geometry?.version) single = null;
        if (bulk?.Version != geometry?.version) bulk = null;
        if (manualPointRounds.TryGetValue(key, out var round))
        {
            if (bulk != null && !SpawnMapPoints.MatchesCutoff(bulk, round.Cutoff, round.Seen)) bulk = null;
            if (single != null && !SpawnMapPoints.MatchesCutoff(single, round.Cutoff, round.Seen)) single = null;
        }
        var site = CurrentPointRound(location, hunt, now);
        if (site is { } active)
        {
            if (bulk != null && !active.Matches(bulk)) bulk = null;
            if (single != null && !active.Matches(single) && !active.SupersededBy(single, pointsUpdatedAt)) single = null;
        }
        var best = single != null && (bulk == null || single.Observed >= bulk.Observed) ? single : bulk;
        double death = ScopedPointDeath(location, hunt, now);
        // Either feed can learn of a new kill before the other one.
        double latest = Math.Max(death, Math.Max(site?.Death ?? 0, best?.Death ?? 0));
        var nest = CurrentNestMap(location, hunt, now, latest);
        if (best != null && nest != null && best.SupersededByNest(nest.Anchor, nest.Death)) best = null;
        bool current = best != null && site is { } verified &&
            best.Current(now, death, verified.Matches(best) ? pointsUpdatedAt : 0);
        return (best, current, nest);
    }

    private void ToggleHuntMapHistory()
    {
        if (VisiblePointMapRequestScope() is not { } location) return;
        historicalPointScope = historicalPointScope == location ? null : location;
        RefreshHuntPointBoard();
    }

    private string? PointDatacenter(string world) => worldCenters.GetValueOrDefault(world)?.dc;

    private double ScopedPointDeath(SpawnLocation location, HuntData hunt, long now) => location.Instance == 0
        ? DeathOf(hunt.en, location.World, now) : 0;

    private uint PointTerritory(HuntData hunt)
    {
        if (huntPointTerritories.TryGetValue(hunt.en, out uint territory)) return territory;
        foreach (var row in dataManager.GetExcelSheet<TerritoryType>())
            if (row.Map.RowId != 0 && row.NotoriousMonsterTerritory.RowId != 0 &&
                Normalize(row.PlaceName.ValueNullable?.Name.ExtractText() ?? "") == Normalize(hunt.map))
            { huntPointTerritories[hunt.en] = row.RowId; return row.RowId; }
        return 0;
    }

    private IEnumerable<uint> KnownPointLines(SpawnLocation origin, HuntData hunt, long now)
    {
        var bear = pointMapObservations.Keys.Concat(manualPointRows.Keys)
            .Where(key => key.World == origin.World && key.Hunt == hunt.en).Select(key => key.Line).Distinct()
            .Where(line => PointMapData(origin with { Instance = line }, hunt, now).Current);
        if (PointDatacenter(origin.World) is { } dc && sharedNestPointDocs.TryGetValue(dc, out var doc))
            return bear.Concat(NestSource.Lines(doc, dc, origin, hunt.en, now));
        return bear;
    }

    private SpawnLocation? PreferredPointScope(HuntData hunt, string world)
    {
        uint territory = PointTerritory(hunt);
        if (territory == 0 || PointDatacenter(world) == null) return null;
        var scope = new SpawnLocation(world, territory, 0);
        int requested = HuntLineOverride(hunt.en, world);
        if (requested > 0) return scope with { Instance = (uint)requested };
        if (CurrentSpawnLocation() is { } current && current.World == world && current.Territory == territory) return current;
        if (huntPointMapOpen && selectedPointLine is { } selected &&
            pointMapOrigin is { } origin && origin.World == world && origin.Territory == territory)
            return scope with { Instance = selected };
        return scope with { Instance = KnownPointLines(scope, hunt, DateTimeOffset.UtcNow.ToUnixTimeSeconds()).Order().FirstOrDefault() };
    }

    private NestSource.Map? CurrentNestMap(SpawnLocation location, HuntData hunt, long seconds, double knownDeath)
    {
        if (PointDatacenter(location.World) is not { } dc || !sharedNestPointDocs.TryGetValue(dc, out var doc)) return null;
        if (nestMaps.TryGetValue(location, out var cached) && cached.Current(seconds, knownDeath)) return cached;
        try
        {
            var nest = NestSource.ParseMap(doc, dc, location, hunt.en, hunt.map, knownDeath, seconds);
            if (nest != null) nestMaps[location] = nest;
            return nest;
        }
        catch (System.IO.InvalidDataException) { return null; }
    }

    private IReadOnlyList<SpawnMapPoint> ResolveHuntMapPoints(SpawnLocation location, HuntData hunt, DateTimeOffset now, out string source, bool history = false)
    {
        long seconds = now.ToUnixTimeSeconds();
        var (observed, current, nest) = PointMapData(location, hunt, seconds);
        bool review = history && observed?.Reviewable(seconds, ScopedPointDeath(location, hunt, seconds)) == true;
        if (review) nest = null;
        if ((current || review || nest != null) && liveMaps.TryGetValue(hunt.en, out var live))
        {
            var tracker = SpawnMapPoints.Build(location, hunt.map, live.ids, live.pts, live.bmob, current || review ? observed?.Flags : null);
            if (tracker.Count != 0)
            {
                if (nest == null) { source = review ? "历史排点" : "熊站排点"; return tracker; }
                source = current ? "主站绿点（熊站+雀巢）" : "雀巢排点";
                return SpawnMapPoints.MergeNest(tracker, nest.Points);
            }
        }
        if (nest != null) { source = "雀巢排点"; return nest.Points; }
        IReadOnlyList<SpawnMapPoint> seed = srankData?.points.TryGetValue(hunt.en, out var geometry) == true
            ? SpawnMapPoints.BuildStatic(location, hunt.en, hunt.map, geometry.ids, geometry.pts, geometry.bm) : [];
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
        var hunt = worldCenters.GetValueOrDefault(world)?.hunts.FirstOrDefault(row => row.en == en);
        if (hunt == null || srankData == null) return;
        if (CurrentSpawnLocation() is { } current && current.World == world && HuntAtLocation(current)?.en == en)
        {
            OpenCurrentHuntMap();
            return;
        }

        uint territory = PointTerritory(hunt);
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
