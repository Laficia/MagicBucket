using SrankFlag;

var directory = Directory.CreateTempSubdirectory("magicbucket-attempts-");
int passed = 0;
void Check(bool ok, string scenario)
{
    if (!ok) throw new Exception("FAIL: " + scenario);
    passed++;
}

try
{
    var journal = new SpawnAttemptJournal(directory.FullName);
    var location = new SpawnLocation("水晶塔", 134, 2);
    var sharedLocation = location with { Territory = 816 };
    var shared = SpawnMapPoints.BuildStatic(sharedLocation, "Aglaope", "伊尔美格", [17, 18], [[29.35f, 5.41f], [20f, 20f]], [17, 18]);
    Check(shared.Count == 1 && shared[0].Id == 17 && shared[0].Status.Contains("B/S"), "verified B/S shared point retained");
    Check(SpawnMapPoints.BuildStatic(sharedLocation, "Aglaope", "伊尔美格", [17], [[20f, 5.41f]], [17]).Count == 0 &&
          SpawnMapPoints.BuildStatic(sharedLocation, "Nandi", "伊尔美格", [17], [[29.35f, 5.41f]], [17]).Count == 0,
          "changed or wrong hunt point was not promoted");
    var entry = new SpawnAttemptRecord(DateTimeOffset.Parse("2026-12-04T12:40:22+08:00"), location.World,
        location.Territory, location.Instance, "中拉诺西亚", "护土精灵", true);
    journal.Add(entry);
    journal.Add(entry with { Success = false });
    journal.Add(entry with { World = "银泪湖" });
    journal.Add(entry with { Territory = 135, Map = "低地拉诺西亚" });
    journal.Add(entry with { Instance = 1 });
    journal.Add(entry with { Instance = 0 });
    var reopened = new SpawnAttemptJournal(directory.FullName);
    var local = reopened.Query(location);
    Check(reopened.Query().Count == 6, "all outcomes retained across reload");
    Check(local.Count == 2 && !local[0].Success && local[1].Success, "independent worlds, maps and instances, newest first");
    Check(local[0].At == entry.At && local[0].At.Offset == TimeSpan.Zero, "UTC roundtrip");
    Check(reopened.Query(location, 1).Count == 1 && reopened.Query(location, 0).Count == 0, "query limits");
    Check(reopened.Query(location with { Instance = 0 }).Count == 1, "uninstanced distinct from numbered lines");
    string file = Path.Combine(directory.FullName, "spawn_attempts.json");
    Directory.CreateDirectory(file + ".tmp");
    try { reopened.Add(entry); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    Check(reopened.Query().Count == 6 && new SpawnAttemptJournal(directory.FullName).Query().Count == 6, "failed write changes neither disk nor memory");
    Directory.Delete(file + ".tmp");
    File.WriteAllText(file, "malformed");
    string? warning = null;
    var corrupt = new SpawnAttemptJournal(directory.FullName, text => warning = text);
    try { corrupt.Add(entry); } catch (InvalidDataException) { }
    Check(warning != null && File.ReadAllText(file) == "malformed" && corrupt.Query().Count == 0, "corruption preserved");

    int[] ids = [10, 11, 12, 13, 14];
    float[][] coordinates = [[15, 16], [20, 21], [25, 26], [0, 0], [float.NaN, 30]];
    var points = SpawnMapPoints.Build(location, "中拉诺西亚", ids, coordinates, [12], new Dictionary<int, char> { [11] = 'y' });
    Check(points.Count == 2 && points[0].Id == 10 && points[0].X == 15 && points[1].Y == 21, "real coordinates; no B points or invalid placeholders");
    Check(points[0].Status == "可踩" && points[1].Status == "玩家排除", "known instance state");
    Check(points.All(point => point.Instance == 2 && point.World == location.World && point.Territory == location.Territory), "marker locality");
    Check(SpawnMapPoints.Build(location, "中拉诺西亚", ids, coordinates, [12], null).All(point => point.Status == "候选点"), "no claim for unknown instance");
    Check(SpawnMapPoints.Build(location, "中拉诺西亚", ids, [[1, 2]], [], null).Count == 0, "mismatched data cannot shift markers");
    var baseline = SpawnMapPoints.Build(location, "中拉诺西亚", ids, coordinates, [12], null);
    var nestPoints = new[]
    {
        baseline[1] with { Id = 1, X = 20.005f, Status = "雀巢候选", Kind = SpawnPointKind.Remaining },
        baseline[0] with { Id = 2, X = 15.002f, Status = "雀巢 · A 怪占点", Kind = SpawnPointKind.Excluded }
    };
    var merged = SpawnMapPoints.MergeNest(points, nestPoints);
    Check(merged is [{ Id: 10, X: 15, Status: "雀巢 · A 怪占点", Kind: SpawnPointKind.Excluded },
        { Id: 11, X: 20, Status: "玩家排除", Kind: SpawnPointKind.Excluded }],
        "green map uses tracker coordinates and merges exclusions by distance, never by point ID");
    Check(SpawnMapPoints.MergeNest(points, [nestPoints[1] with { X = 20f, Y = 21f }])[1].Status == "玩家排除",
        "the original tracker reason wins when both exclude the same point");
    Check(SpawnMapPoints.MergeNest(points, [nestPoints[1] with { World = "其他服" }])[0].Kind == SpawnPointKind.Remaining &&
          SpawnMapPoints.MergeNest(points, [nestPoints[1] with { Instance = 1 }])[0].Kind == SpawnPointKind.Remaining &&
          SpawnMapPoints.MergeNest(points, [nestPoints[1] with { Territory = 135 }])[0].Kind == SpawnPointKind.Remaining,
          "other worlds, instances and territories cannot colour the map");
    Check(SpawnMapPoints.MergeNest(points, [nestPoints[1] with { X = 15.54f }])[0].Kind == SpawnPointKind.Excluded &&
          SpawnMapPoints.MergeNest(points, [nestPoints[1] with { X = 15.5f, Y = 16.25f }])[0].Kind == SpawnPointKind.Remaining,
          "the nearest non-B point must be within the site's 0.55 map units");
    Check(SpawnMapPoints.MergeNest(baseline, nestPoints) is [{ Id: 10, Kind: SpawnPointKind.Excluded }, { Id: 11, Kind: SpawnPointKind.Remaining }],
          "Nest alone can colour a complete, matching tracker catalogue");
    Check(SpawnMapPoints.MergeNest(baseline, [nestPoints[1]]) is [{ Id: 2, Kind: SpawnPointKind.Excluded }] &&
          SpawnMapPoints.MergeNest(baseline, []).All(point => point.Kind == SpawnPointKind.Candidate),
          "incomplete geometry uses only actual Nest points, no source invents green points");
    Check(SpawnMapPoints.Fresh(990, 1000, 980, 120) && !SpawnMapPoints.Fresh(900, 1020, 0, 120) &&
          !SpawnMapPoints.Fresh(900, 910, 905, 360) && !SpawnMapPoints.Fresh(2000, 1000, 0, 360), "expiry, newer death and future dates are not current");
    const string capturedFormat = """{"dc":"豆豆柴","world":"水晶塔","source":"tracker","line":1,"hunt":"Brontes","huntName":"Brontes","version":2,"observedAt":990,"cacheStatus":"saved","timer":{"line":1,"lastDeathTime":852,"lastMarkTime":858},"cutoff":858,"points":{"21":{"state":true,"verified":true}}}""";
    using var validRow = System.Text.Json.JsonDocument.Parse(capturedFormat);
    using var staleRow = System.Text.Json.JsonDocument.Parse(capturedFormat.Replace("saved","stale"));
    using var numberedRow = System.Text.Json.JsonDocument.Parse(capturedFormat.Replace("\"huntName\":\"Brontes\"", "\"huntName\":\"Brontes 1\""));
    Check(SpawnMapPoints.SiteInstance(validRow.RootElement, "Brontes") == 0 && SpawnMapPoints.SiteInstance(numberedRow.RootElement, "Brontes") == 1,
          "source default line and explicit line one are distinct");
    using var inconsistent = System.Text.Json.JsonDocument.Parse(capturedFormat.Replace("\"Brontes\"", "\"Brontes 3\""));
    Check(SpawnMapPoints.SiteInstance(inconsistent.RootElement, "Brontes") == null, "mismatched declared and actual instance rejected");
    var allClasses = SpawnMapPoints.Build(location, "中拉诺西亚", [1,2,3], [[10,10],[11,11],[12,12]], [],
        new Dictionary<int,char> { [1]='a', [2]='r', [3]='y' });
    Check(allClasses.All(p => p.Kind == SpawnPointKind.Excluded), "admin, verified and player explicit reports are all exclusions");
    var current = SpawnMapPoints.ParseObservation(validRow.RootElement, "水晶塔", "Brontes", 0, 2, [21], "豆豆柴");
    var stale = SpawnMapPoints.ParseObservation(staleRow.RootElement, "水晶塔", "Brontes", 0, 2, [21], "豆豆柴");
    Check(current?.Current(1000, 852) == true && current.Flags.GetValueOrDefault(21) == 'r' &&
          stale?.Current(1000, 852) == false && stale.Reviewable(1000, 852) && !stale.Reviewable(1000, 890), "fresh and same-round historical are distinct from previous round");
    Check(SpawnMapPoints.MatchesCutoff(current!, 858, 995) && !SpawnMapPoints.MatchesCutoff(current!, 920, 995), "pending new cutoff invalidates historical row");
    Check(!current!.SupersededByNest(862, 862) && current.SupersededByNest(872, 872) && current.SupersededByNest(862, 0),
          "new Nest kills or maintenance invalidate older tracker exclusions while minor clock skew does not");
    Check(SpawnMapPoints.ParseObservation(validRow.RootElement, "其他服", "Brontes", 0, 2, [21], "豆豆柴") == null &&
          SpawnMapPoints.ParseObservation(validRow.RootElement, "水晶塔", "Brontes", 1, 2, [21], "豆豆柴") == null &&
          SpawnMapPoints.ParseObservation(validRow.RootElement, "水晶塔", "Brontes", 0, 3, [21], "豆豆柴") == null &&
          SpawnMapPoints.ParseObservation(validRow.RootElement, "水晶塔", "Brontes", 0, 2, [22], "豆豆柴") == null, "wrong world, line, version, or point ID rejects detail");
    foreach (var (dc, world) in new[] { ("陆行鸟", "晨曦王座"), ("莫古力", "白银乡"), ("猫小胖", "摩杜纳") })
    {
        using var row = System.Text.Json.JsonDocument.Parse(capturedFormat.Replace("豆豆柴", dc).Replace("水晶塔", world));
        Check(SpawnMapPoints.ParseObservation(row.RootElement, world, "Brontes", 0, 2, [21], dc)?.Current(1000, 852) == true &&
            SpawnMapPoints.ParseObservation(row.RootElement, world, "Brontes", 0, 2, [21], "豆豆柴") == null,
            $"{dc}: a Bear point observation must match the actual datacenter");
    }
    using var verifiedSnapshot = System.Text.Json.JsonDocument.Parse("""
        {"source":"tracker","updatedAt":1980,"status":{"error":null},"timers":{
          "陆行鸟":{"dc":"陆行鸟","source":"tracker","generated":1979,
            "trackerStatus":{"state":"ok","lastSuccessAt":1979},
            "live":{"晨曦王座":{"Brontes":[[1,852,false],[2,853,false]]}},
            "trackerMeta":{"晨曦王座":{"Brontes":[{"line":1,"lastMarkTime":858},{"line":2,"lastMarkTime":859}]}}}}}
        """);
    using var failedSnapshot = System.Text.Json.JsonDocument.Parse(
        verifiedSnapshot.RootElement.GetRawText().Replace("\"error\":null", "\"error\":\"HTTP 503\""));
    using var dormantRow = System.Text.Json.JsonDocument.Parse(capturedFormat.Replace("豆豆柴", "陆行鸟")
        .Replace("水晶塔", "晨曦王座").Replace("\"cacheStatus\":\"saved\"", "\"cacheStatus\":\"saved\",\"dormant\":true"));
    var dormant = SpawnMapPoints.ParseObservation(dormantRow.RootElement, "晨曦王座", "Brontes", 0, 2, [21], "陆行鸟")!;
    double verifiedAt = SpawnMapPoints.VerifiedAt(verifiedSnapshot.RootElement, 2000);
    var bearTimers = verifiedSnapshot.RootElement.GetProperty("timers");
    Check(!dormant.Current(2000, 852) && dormant.Current(2000, 852, verifiedAt) &&
        !dormant.Current(2000, 852, SpawnMapPoints.VerifiedAt(failedSnapshot.RootElement, 2000)) &&
        !dormant.Current(2000, 852, SpawnMapPoints.VerifiedAt(verifiedSnapshot.RootElement, 4000)),
        "an older dormant observation requires a recent, healthy revalidation");
    var round = SpawnMapPoints.ReadRound(bearTimers, "晨曦王座", "陆行鸟", "Brontes", 1, 2000);
    Check(round?.Matches(dormant) == true &&
        SpawnMapPoints.ReadRound(bearTimers, "晨曦王座", "陆行鸟", "Brontes", 2, 2000)?.Matches(dormant) == false &&
        round?.Matches(dormant with { Cutoff = 859 }) == false && !dormant.Current(2000, 900, verifiedAt),
        "new round or different line rejects revalidated Bear observations");
    Check(round?.SupersededBy(dormant with { Observed = 1990, Cutoff = 859 }, verifiedAt) == true &&
        round?.SupersededBy(dormant with { Observed = 1990, Cutoff = 857 }, verifiedAt) == false &&
        round?.SupersededBy(dormant with { Observed = 1970, Death = 900 }, verifiedAt) == false,
        "only a newer scoped observation for a newer round can overtake the bulk snapshot");
    foreach (string broken in new[]
    {
        bearTimers.GetRawText().Replace("\"dc\":\"陆行鸟\"", "\"dc\":\"猫小胖\""),
        bearTimers.GetRawText().Replace("\"source\":\"tracker\"", "\"source\":\"nest\""),
        bearTimers.GetRawText().Replace("\"generated\":1979", "\"generated\":1200"),
        bearTimers.GetRawText().Replace("\"lastSuccessAt\":1979", "\"lastSuccessAt\":1200"),
        bearTimers.GetRawText().Replace("\"state\":\"ok\"", "\"state\":\"error\""),
        bearTimers.GetRawText().Replace("\"line\":1", "\"line\":3")
    })
    {
        using var wrong = System.Text.Json.JsonDocument.Parse(broken);
        Check(SpawnMapPoints.ReadRound(wrong.RootElement, "晨曦王座", "陆行鸟", "Brontes", 1, 2000) == null,
            "a healthy global snapshot cannot validate missing, stale or wrong-datacenter timers");
    }
    string siteBody = capturedFormat;
    var siteWorld = location with { Instance = 0 };
    using (var site = new HttpClient(new FakeMapServer((request, _) =>
    {
        Check(request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == "/api/tracker-points" &&
          Uri.UnescapeDataString(request.RequestUri.Query) == "?dc=豆豆柴&world=水晶塔&hunt=Brontes&line=1", "single scoped GET with normalized default line");
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(siteBody) });
    })))
    {
        var detail = await AssistBearMap.FetchSite(site, siteWorld, "Brontes", 2, [21], default, "豆豆柴");
        Check(detail.Row?.Flags.Count == 1 && detail.Cutoff == 858, "valid response retains explicit red");
        siteBody = """{"pending":true,"cutoff":920,"dc":"豆豆柴","world":"水晶塔","source":"tracker","hunt":"Brontes","line":1}""";
        detail = await AssistBearMap.FetchSite(site, siteWorld, "Brontes", 2, [21], default, "豆豆柴");
        Check(detail.Row == null && detail.Pending && detail.Cutoff == 920 && detail.Notice.Contains("同步"), "200 pending is not all-green and can invalidate preceding round");
        siteBody = capturedFormat.Replace("\"21\":{\"state\":true,\"verified\":true}", "");
        detail = await AssistBearMap.FetchSite(site, siteWorld, "Brontes", 2, [21], default, "豆豆柴");
        Check(detail.Row?.Flags.Count == 0 && detail.Row.Current(1000, 852), "explicit empty points in verified current row means zero exclusions");
    }
    string outsideDog = """{"source":"tracker","dc":"陆行鸟","world":"晨曦王座","hunt":"Brontes","line":2,"huntName":"Brontes 2","version":2,"observedAt":990,"cacheStatus":"saved","timer":{"line":2,"lastDeathTime":852,"lastMarkTime":858},"cutoff":858,"points":{}}""";
    var scopedLocation = location with { World = "晨曦王座", Instance = 2 };
    var scopeStatus = System.Net.HttpStatusCode.OK;
    using (var site = new HttpClient(new FakeMapServer((request, _) =>
    {
        Check(request.RequestUri!.Scheme == "https" &&
            Uri.UnescapeDataString(request.RequestUri.Query) == "?dc=陆行鸟&world=晨曦王座&hunt=Brontes&line=2",
            "Bird point request goes to the shared HTTPS service with its exact line");
        var response = new HttpResponseMessage(scopeStatus) { Content = new StringContent(outsideDog) };
        if (scopeStatus == System.Net.HttpStatusCode.TooManyRequests) response.Headers.RetryAfter = new(TimeSpan.FromMinutes(2));
        return Task.FromResult(response);
    })))
    {
        var detail = await AssistBearMap.FetchSite(site, scopedLocation, "Brontes", 2, [21], default, "陆行鸟");
        Check(detail.Row?.Current(1000, 852) == true, "same-world and same-line Bird response is usable");
        outsideDog = """{"source":"tracker","dc":"陆行鸟","world":"晨曦王座","hunt":"Brontes","line":2,"unreported":true,"points":{},"cutoff":0}""";
        detail = await AssistBearMap.FetchSite(site, scopedLocation, "Brontes", 2, [21], default, "陆行鸟");
        Check(detail.Row == null && !detail.Pending && detail.Cutoff == 0, "unreported line is eligible for same-line fallback and cannot mark all green");
        outsideDog = """{"source":"tracker","dc":"陆行鸟","world":"晨曦王座","hunt":"Brontes","line":1,"pending":true,"cutoff":999}""";
        detail = await AssistBearMap.FetchSite(site, scopedLocation, "Brontes", 2, [21], default, "陆行鸟");
        Check(detail.Row == null && !detail.Pending && detail.Cutoff == 0, "a different line cannot invalidate this round");
        scopeStatus = System.Net.HttpStatusCode.ServiceUnavailable;
        detail = await AssistBearMap.FetchSite(site, scopedLocation, "Brontes", 2, [21], default, "陆行鸟");
        Check(detail.Row == null && !detail.Pending && detail.Retry == TimeSpan.Zero, "an outage yields no Bear points");
        scopeStatus = System.Net.HttpStatusCode.TooManyRequests;
        detail = await AssistBearMap.FetchSite(site, scopedLocation, "Brontes", 2, [21], default, "陆行鸟");
        Check(detail.Row == null && detail.Retry == TimeSpan.FromMinutes(2), "shared point limiter retains its retry deadline");
    }
    foreach (var (dc, world) in new[] { ("豆豆柴", "水晶塔"), ("莫古力", "白银乡"), ("猫小胖", "摩杜纳"), ("陆行鸟", "晨曦王座") })
    {
        string scopedBody = capturedFormat.Replace("豆豆柴", dc).Replace("水晶塔", world);
        using var site = new HttpClient(new FakeMapServer((request, _) =>
        {
            Check(request.Method == HttpMethod.Get && request.Content == null &&
                request.RequestUri!.GetLeftPart(UriPartial.Path) == "https://119.29.119.179/api/tracker-points" &&
                Uri.UnescapeDataString(request.RequestUri.Query) == $"?dc={dc}&world={world}&hunt=Brontes&line=1",
                $"{dc}: only the main site's scoped HTTPS GET is used");
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(scopedBody) });
        }));
        var scope = siteWorld with { World = world };
        var detail = await AssistBearMap.FetchSite(site, scope, "Brontes", 2, [21], default, dc);
        Check(detail.Row?.Current(1000, 852) == true, $"{dc}: accept the matching world");
        detail = await AssistBearMap.FetchSite(site, scope with { Instance = 1 }, "Brontes", 2, [21], default, dc);
        Check(detail.Row == null, $"{dc}: uninstanced reports cannot mark numbered line one");
        scopedBody = scopedBody.Replace(dc, "其他大区");
        detail = await AssistBearMap.FetchSite(site, scope, "Brontes", 2, [21], default, dc);
        Check(detail.Row == null && detail.Cutoff == 0, $"{dc}: reject responses from another datacenter");
    }
    var cache = new AssistBearMap();
    var now = DateTimeOffset.UtcNow;
    Check(cache.Begin(location, now, out _) && !cache.Begin(location, now, out _), "coalesced clicks");
    cache.End(location with { Instance = 3 }, now, TimeSpan.Zero);
    Check(cache.Pending == location, "other responses cannot release a pending request");
    cache.End(location, now, TimeSpan.Zero);
    Check(!cache.Begin(location, now.AddSeconds(14), out _), "throttle subsequent requests");
    Check(cache.Begin(location, now.AddSeconds(15), out _), "explicit next request");
    cache.End(location, now.AddSeconds(16), TimeSpan.Zero);
    cache.MarkSiteQuery(location, now.AddSeconds(16));
    Check(!cache.Begin(location, now.AddMinutes(2), out _) && cache.Begin(location with { Instance = 0 }, now.AddMinutes(2), out _),
        "world/map/instance query cooldown");
    cache.End(location with { Instance = 0 }, now.AddMinutes(2), TimeSpan.Zero);
    Check(cache.Begin(location, now.AddMinutes(3), out _), "manual refresh after TTL");
    cache.End(location, now.AddMinutes(3), TimeSpan.FromMinutes(3));
    Check(!cache.Begin(location with { Instance = 3 }, now.AddMinutes(5), out _) &&
        cache.Begin(location with { Instance = 3 }, now.AddMinutes(6), out _), "global rate limit across locations");
    float[] rowEnds = [28, 88, 113, 172, 201, 240, 271, 303];
    foreach (var (top, height) in new[] { (0, 70), (201, 65), (88, 25), (270, 32), (28, 60), (0, 800), (180, 2) })
    {
        var (first, after) = SpawnAssistViewport.Visible(rowEnds, top, height);
        var visible = Enumerable.Range(first, after - first);
        var expected = Enumerable.Range(0, rowEnds.Length).Where(index => (index == 0 ? 0 : rowEnds[index - 1]) < top + height && rowEnds[index] > top);
        Check(visible.SequenceEqual(expected), "alternating quick scroll and resize display all and only intersecting rows");
    }
    Check(SpawnAssistViewport.Visible(rowEnds.AsSpan(0, 1), 200, 50) == (1, 1) &&
        SpawnAssistViewport.Visible([], 0, 80) == (0, 0), "shrinking and empty list leave no orphan rows");
    using var nest = System.Text.Json.JsonDocument.Parse("""
        {"source":"nest","dc":"莫古力","observedAt":2000,
         "maps":{"Nandi":{"territory":135,"points":[[20,25],[22,21]]}},
         "worlds":{"白银乡":{"Nandi":{
           "1":{"anchor":1200,"kill":1200,"anchorType":"kill","start":1990,"end":2300,"excluded":{"1":"A"}},
           "2":{"anchor":1310,"kill":1310,"anchorType":"kill","start":2110,"end":2300,"excluded":{"2":"B"}}
         }},"神拳痕":{"Nandi":{"0":{"anchor":1750,"kill":0,"anchorType":"reboot","start":2310,"end":2650}}},
          "白金幻象":{"Nandi":{"0":{"anchor":1750,"kill":1750,"anchorType":"kill","start":0,"end":2650}}}}}
        """);
    var nestLocation = new SpawnLocation("白银乡", 135, 0);
    var feed = nest.RootElement;
    Check(NestSource.Lines(feed, "莫古力", nestLocation, "Nandi", 2000).SequenceEqual(new uint[] { 1, 2 }), "discover exact remote lines");
    Check(NestSource.Lines(feed, "莫古力", nestLocation with { Territory = 99 }, "Nandi", 2000).Length == 0, "wrong territory has no Nest lines");
    Check(NestSource.ParseMap(feed, "莫古力", nestLocation, "Nandi", "拉诺西亚高地", 0, 2000) == null, "uninstanced does not adopt either line");
    var firstLine = NestSource.ParseMap(feed, "莫古力", nestLocation with { Instance = 1 }, "Nandi", "拉诺西亚高地", 1210, 2000);
    Check(firstLine?.Points is [{ Kind: SpawnPointKind.Excluded }, { Kind: SpawnPointKind.Remaining }], "minor cross-source timestamp skew stays in round");
    var secondLine = NestSource.ParseMap(feed, "莫古力", nestLocation with { Instance = 2 }, "Nandi", "拉诺西亚高地", 1310, 2000);
    Check(secondLine?.Points is [{ Kind: SpawnPointKind.Remaining }, { Kind: SpawnPointKind.Excluded }], "another line's exclusion stays separate");
    Check(firstLine?.Current(2000, 1260) == false && firstLine.Current(2721, 1200) == false, "new round and expired snapshot are rejected");
    var timers = NestSource.Timers(feed, "莫古力", 2000);
    Check(timers["Nandi|白银乡"] is { Anchor: 1310, OpensAt: 2110, EndsAt: 2300, Maintenance: false }, "use the exact window of the most recent valid instance");
    Check(timers["Nandi|神拳痕"] is { Anchor: 1750, Death: 0, OpensAt: 2310, Maintenance: true }, "maintenance window works before any recorded kill");
    Check(!timers.ContainsKey("Nandi|白金幻象"), "an absent window cannot imply open");
    Check(!timers["Nandi|白银乡"].HasNewerRecord(1313) && timers["Nandi|白银乡"].HasNewerRecord(1400), "fresh local kills supersede a previous Nest cycle");
    Check(!timers["Nandi|白银乡"].Current(3201) && NestSource.Timers(feed, "豆豆柴", 2000).Count == 0, "reject expired or wrong-datacenter timers");
    foreach (var (dc, world) in new[] { ("豆豆柴", "水晶塔"), ("陆行鸟", "晨曦王座"), ("猫小胖", "摩杜纳") })
    {
        using var alternate = System.Text.Json.JsonDocument.Parse(feed.GetRawText().Replace("莫古力", dc).Replace("白银乡", world));
        var scope = nestLocation with { World = world, Instance = 2 };
        var fallback = NestSource.ParseMap(alternate.RootElement, dc, scope, "Nandi", "拉诺西亚高地", 1310, 2000);
        Check(fallback?.Points is [{ X: 20, Kind: SpawnPointKind.Remaining }, { X: 22, Kind: SpawnPointKind.Excluded }] &&
            NestSource.ParseMap(alternate.RootElement, dc, scope with { Instance = 3 }, "Nandi", "拉诺西亚高地", 1310, 2000) == null,
            $"{dc}: keep the fallback source's coordinates and exact line exclusions");
    }
    Console.WriteLine($"PASS: {passed} attempt, spawn map and viewport checks.");
}
finally { directory.Delete(true); }

sealed class FakeMapServer(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> invoke) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => invoke(request, token);
}
