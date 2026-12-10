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
    var reported = baseline[0] with { Status = "熊站候选", Kind = SpawnPointKind.Remaining };
    var resolved = SpawnMapPoints.MergeBear(location, baseline, [reported]);
    Check(resolved[0].Kind == SpawnPointKind.Remaining && resolved[1].Kind == SpawnPointKind.Candidate &&
          resolved[1].Status.Contains("未确认"), "candidate-only feed does not falsely certify omitted points as excluded");
    Check(SpawnMapPoints.MergeBear(location, baseline, []).All(point => point.Kind == SpawnPointKind.Candidate), "empty report must not mark all excluded");
    Check(SpawnMapPoints.MergeBear(location, baseline, [reported with { World = "其他服" }]).All(point => point.Kind == SpawnPointKind.Candidate) &&
          SpawnMapPoints.MergeBear(location, baseline, [reported with { Instance = 1 }]).All(point => point.Kind == SpawnPointKind.Candidate),
          "other worlds or instances cannot colour this map");
    Check(SpawnMapPoints.MergeBear(location, baseline, [reported with { X = reported.X + 1 }]).All(point => point.Kind != SpawnPointKind.Excluded),
          "different point catalogue cannot imply exclusions by omission");
    Check(SpawnMapPoints.MergeBear(location, [reported, baseline[1] with { Status = "候选点 · B/S 共用" }], [reported])[1].Kind == SpawnPointKind.Candidate,
          "external B/S additions are not part of the bear exclusion universe");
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
    var current = SpawnMapPoints.ParseObservation(validRow.RootElement, "水晶塔", "Brontes", 0, 2, [21]);
    var stale = SpawnMapPoints.ParseObservation(staleRow.RootElement, "水晶塔", "Brontes", 0, 2, [21]);
    Check(current?.Current(1000, 852) == true && current.Flags.GetValueOrDefault(21) == 'r' &&
          stale?.Current(1000, 852) == false && stale.Reviewable(1000, 852) && !stale.Reviewable(1000, 890), "fresh and same-round historical are distinct from previous round");
    Check(SpawnMapPoints.MatchesCutoff(current!, 858, 995) && !SpawnMapPoints.MatchesCutoff(current!, 920, 995), "pending new cutoff invalidates historical row");
    Check(SpawnMapPoints.ParseObservation(validRow.RootElement, "其他服", "Brontes", 0, 2, [21]) == null &&
          SpawnMapPoints.ParseObservation(validRow.RootElement, "水晶塔", "Brontes", 1, 2, [21]) == null &&
          SpawnMapPoints.ParseObservation(validRow.RootElement, "水晶塔", "Brontes", 0, 3, [21]) == null &&
          SpawnMapPoints.ParseObservation(validRow.RootElement, "水晶塔", "Brontes", 0, 2, [22]) == null, "wrong world, line, version, or point ID rejects detail");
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
    Check(SpawnMapPoints.MatchesRound(bearTimers, "晨曦王座", "陆行鸟", "Brontes", 1, dormant) &&
        !SpawnMapPoints.MatchesRound(bearTimers, "晨曦王座", "陆行鸟", "Brontes", 2, dormant) &&
        !SpawnMapPoints.MatchesRound(bearTimers, "晨曦王座", "陆行鸟", "Brontes", 1, dormant with { Cutoff = 859 }) &&
        !dormant.Current(2000, 900, verifiedAt), "new round or different line rejects revalidated Bear observations");
    string siteBody = capturedFormat;
    var siteWorld = location with { Instance = 0 };
    using (var site = new HttpClient(new FakeMapServer((request, _) =>
    {
        Check(request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == "/api/tracker-points" &&
          Uri.UnescapeDataString(request.RequestUri.Query) == "?dc=豆豆柴&world=水晶塔&hunt=Brontes&line=1", "single scoped GET with normalized default line");
        return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(siteBody) });
    })))
    {
        var detail = await AssistBearMap.FetchSite(site, siteWorld, "Brontes", 2, [21], default);
        Check(detail.Row?.Flags.Count == 1 && detail.Cutoff == 858, "valid response retains explicit red");
        siteBody = """{"pending":true,"cutoff":920,"dc":"豆豆柴","world":"水晶塔","source":"tracker","hunt":"Brontes","line":1}""";
        detail = await AssistBearMap.FetchSite(site, siteWorld, "Brontes", 2, [21], default);
        Check(detail.Row == null && detail.Pending && detail.Cutoff == 920 && detail.Notice.Contains("同步"), "200 pending is not all-green and can invalidate preceding round");
        siteBody = capturedFormat.Replace("\"21\":{\"state\":true,\"verified\":true}", "");
        detail = await AssistBearMap.FetchSite(site, siteWorld, "Brontes", 2, [21], default);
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
    string responseBody = """{"spawnPoints":[{"key":"SpawnPoint72","x":10.8,"y":32.5}]}""";
    var status = System.Net.HttpStatusCode.OK;
    string huntKey = "";
    using var client = new HttpClient(new FakeMapServer(async (request, cancellation) =>
    {
        Check(request.Method == HttpMethod.Post && request.RequestUri == AssistBearMap.Endpoint, "single known public endpoint");
        using var body = System.Text.Json.JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellation));
        Check(body.RootElement.EnumerateObject().Count() == 2 && body.RootElement.GetProperty("WorldName").GetString() == location.World, "only world and hunt sent");
        huntKey = body.RootElement.GetProperty("HuntName").GetString()!;
        var response = new HttpResponseMessage(status) { Content = new StringContent(responseBody) };
        response.Headers.RetryAfter = new(TimeSpan.FromMinutes(3));
        return response;
    }));
    var (remote, _) = await AssistBearMap.Fetch(client, location, "中拉诺西亚", "Croque-mitaine", default);
    Check(huntKey == "Croque-mitaine 2" && remote is [{ Id: 72, X: 10.8f, Instance: 2, Status: "熊站候选" }], "instance suffix and returned coordinates retained");
    responseBody = """{"spawnPoints":[]}""";
    var (empty, _) = await AssistBearMap.Fetch(client, location with { Instance = 0 }, "中拉诺西亚", "Croque-mitaine", default);
    Check(huntKey == "Croque-mitaine" && empty is { Count: 0 }, "no suffix when uninstanced, empty response authoritative");
    responseBody = """{"spawnPoints":[{"key":"SpawnPoint3","x":1,"y":0}]}""";
    try { await AssistBearMap.Fetch(client, location, "中拉诺西亚", "Croque-mitaine", default); Check(false, "zero coordinate accepted"); }
    catch (InvalidDataException) { Check(true, "reject malformed response"); }
    status = System.Net.HttpStatusCode.TooManyRequests;
    var limited = await AssistBearMap.Fetch(client, location, "中拉诺西亚", "Croque-mitaine", default);
    Check(limited.Points == null && limited.RetryAfter == TimeSpan.FromMinutes(3), "server backoff");
    var cache = new AssistBearMap();
    var now = DateTimeOffset.UtcNow;
    Check(cache.Begin(location, now, out _) && !cache.Begin(location, now, out _), "coalesced clicks");
    cache.End(location, location with { Instance = 3 }, now, remote, TimeSpan.Zero);
    Check(cache.Find(location) == null && !cache.Begin(location, now.AddSeconds(14), out _), "discard after travel and throttle subsequent requests");
    Check(cache.Begin(location, now.AddSeconds(15), out _), "explicit next request");
    cache.End(location, location, now.AddSeconds(16), remote, TimeSpan.Zero);
    Check(cache.Find(location)?.Points.Count == 1 && cache.Find(location with { Instance = 0 }) == null &&
        !cache.Begin(location, now.AddMinutes(2), out _), "world/map/instance snapshot cache");
    Check(cache.Begin(location, now.AddMinutes(3), out _), "manual refresh after TTL");
    cache.End(location, location, now.AddMinutes(3), null, limited.RetryAfter);
    Check(!cache.Begin(location with { Instance = 3 }, now.AddMinutes(5), out _) && cache.Find(location)?.Points.Count == 1,
        "global rate limit across locations and preserved previous success");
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
