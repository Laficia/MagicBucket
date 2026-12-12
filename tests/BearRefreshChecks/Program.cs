using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using SrankFlag;

int checks = 0;
var hunts = new[] { "The Garlok", "Nandi" };
var worlds = new[] { "白银乡" };
const string html = "<input value='anonymous-test' type='hidden' name='csrfmiddlewaretoken'>";
const string payload = """
{"timers":[
{"huntName":"The Garlok","worldName":"白银乡","lastDeathTime":100,"isMaint":true},
{"huntName":"The Garlok","worldName":"白银乡","lastDeathTime":200,"isMaint":false},
{"huntName":"Nandi","worldName":"白银乡","lastDeathTime":0,"isMaint":false},
{"huntName":"The Garlok","worldName":"水晶塔","lastDeathTime":999},
{"huntName":"SS Minion","worldName":"白银乡","lastDeathTime":999},
{"huntName":"Nandi","worldName":"白银乡","lastDeathTime":"bad"}]}
""";

using (var handler = new FakeHandler(async (request, token) =>
{
    if (request.Method == HttpMethod.Get) return Response(html);
    Check(request.RequestUri?.AbsolutePath == "/api/lastDeathTimers", "Unexpected endpoint");
    Check(request.Headers.GetValues("X-CSRFToken").Single() == "anonymous-test", "Anonymous CSRF session missing");
    using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
    Check(body.RootElement.GetProperty("RankType").GetString() == "sRank", "RankType is case sensitive");
    Check(body.RootElement.GetProperty("QueryDeathTimers").EnumerateArray().Select(x => x.GetString()).SequenceEqual(worlds), "Query escaped selected worlds");
    return Response(payload);
}))
using (var http = new HttpClient(handler))
using (var client = new BearBulkClient(http))
{
    var traffic = new BearTraffic();
    var first = await client.FetchAsync(hunts, worlds, default, traffic);
    Check(traffic.SessionRequests == 1 && traffic.TimerRequests == 1 && traffic.UploadBytes > 0 &&
        traffic.DecodedBytes == Encoding.UTF8.GetByteCount(html) + Encoding.UTF8.GetByteCount(payload), "Cold refresh traffic was not measured");
    Check(first.Count == 2, "Unrelated worlds or SS minions entered the S list");
    Check(first["The Garlok|白银乡"] == new BearTimer(200, false), "A newer kill retained old maintenance");
    Check(first["Nandi|白银乡"].Timestamp == 0, "Explicit unknown record was dropped");
    var warm = new BearTraffic();
    await client.FetchAsync(hunts, worlds, default, warm);
    Check(warm.SessionRequests == 0 && warm.TimerRequests == 1 && warm.DecodedBytes == Encoding.UTF8.GetByteCount(payload), "Warm refresh fetched more than a batch");
    Check(handler.GetCount == 1 && handler.PostCount == 2, "Refresh did not reuse its anonymous session");
}

using (var document = JsonDocument.Parse("""{"timers":[{"huntName":"Nandi","worldName":"白银乡","lastDeathTime":100,"isMaint":true}]}"""))
{
    var partial = BearBulkClient.Parse(document.RootElement, hunts.ToHashSet(), worlds.ToHashSet());
    Check(partial.Count == 1 && partial["Nandi|白银乡"].Maintenance, "Partial batch lost its maintenance baseline");
    var missing = hunts.Select(h => h + "|白银乡").Where(key => !partial.ContainsKey(key)).ToArray();
    Check(missing.SequenceEqual(["The Garlok|白银乡"]), "Fallback would repeat completed batch entries");
}

using (var handler = new FakeHandler((request, _) => Task.FromResult(
    request.Method == HttpMethod.Get ? Response(html) : Response("", HttpStatusCode.Forbidden))))
using (var http = new HttpClient(handler))
using (var client = new BearBulkClient(http))
{
    await Throws<HttpRequestException>(() => client.FetchAsync(hunts, worlds, default));
    Check(handler.GetCount == 1 && handler.PostCount == 1, "Forbidden response resent requests in the same refresh");
}

using (var handler = new FakeHandler((request, _) =>
{
    if (request.Method == HttpMethod.Get) return Task.FromResult(Response(html));
    var response = Response("rate limited", HttpStatusCode.TooManyRequests);
    response.Headers.RetryAfter = new(TimeSpan.FromMinutes(12));
    return Task.FromResult(response);
}))
using (var http = new HttpClient(handler))
using (var client = new BearBulkClient(http))
{
    var traffic = new BearTraffic();
    await Throws<HttpRequestException>(() => client.FetchAsync(hunts, worlds, default, traffic));
    Check(handler.PostCount == 1, "Rate limit was retried immediately");
    Check(traffic.RetryAfter == TimeSpan.FromMinutes(12), "Retry-After was discarded");
}

using (var handler = new FakeHandler(async (_, token) => { await Task.Delay(Timeout.Infinite, token); return Response(""); }))
using (var http = new HttpClient(handler))
using (var client = new BearBulkClient(http))
using (var cancel = new CancellationTokenSource(25))
{
    await Throws<OperationCanceledException>(() => client.FetchAsync(hunts, worlds, cancel.Token));
    Check(handler.PostCount == 0, "Canceled DC switch continued loading");
}

var now = new DateTime(2026, 11, 18, 3, 0, 0, DateTimeKind.Utc);
HuntBoard? ParseBoard(string json)
{
    using var document = JsonDocument.Parse(json);
    return HuntBoard.Parse(document.RootElement, world => world == "水晶塔", 100000);
}
Check(ParseBoard("{}") == null, "Missing relay data cannot release active hunts");
Check(ParseBoard("""{"relay":{}}""") is { Entries.Count: 0 }, "Recognise a genuinely empty board");
Check(ParseBoard("""{"relay":{"其他大区":{}}}""") == null, "A foreign DC is not an empty current board");
Check(ParseBoard("""{"relay":{"水晶塔":{"Safat":[]}}}""") == null, "Malformed data is not an empty current board");
var board = ParseBoard("""{"generated":99900,"relay":{"水晶塔":{"Safat":[99800,1,2]},"其他大区":{"Safat":[100000,1,2]}}}""")!;
Check(board.Current(101200) && !board.Current(101201), "Cached snapshot expires 20 minutes after last successful fetch");
Check(board.WorldCount == 1 && board.Entries.Single().World == "水晶塔", "Only main DC matches");
var quiet = ParseBoard("""{"generated":91000,"relay":{"水晶塔":{"Safat":[91000,1,2]}}}""")!;
Check(quiet.Current(100000) && !quiet.Entries.Single().Expired(100000), "Two quiet hours do not invalidate a reachable board");
Check(quiet.ObservedAt == 100000 && quiet.GeneratedAt == 91000, "Keep reception and server generation timestamps separate");
var spawn = board.Entries.Single();
Check(!spawn.Expired(171800) && spawn.Expired(171801), "20 hour spawn limit");
Check(!spawn.Killed(99769) && spawn.Killed(99770), "Kill tolerance");
var interval = TimeSpan.FromMinutes(3);
var pending = new TaskCompletionSource();
Check(!BearRefreshPolicy.CanPoll("豆豆柴", pending.Task, interval, interval), "No overlapping polls");
pending.SetResult();
Check(!BearRefreshPolicy.CanPoll("豆豆柴", pending.Task, interval - TimeSpan.FromSeconds(1), interval), "An HTTP failure must not bypass throttling");
Check(BearRefreshPolicy.CanPoll("豆豆柴", pending.Task, interval, interval), "Completed request must not prevent the next poll");
Check(BearRefreshPolicy.CanPoll("豆豆柴", Task.FromCanceled(new CancellationToken(true)), interval, interval), "Cancelled request must not stall polling");
foreach (string dc in new[] { "陆行鸟", "猫小胖", "莫古力" })
    Check(!BearRefreshPolicy.CanPoll(dc, null, interval, TimeSpan.Zero), "No automatic main-site polling outside 豆豆柴");
Check(BearRefreshPolicy.NextPublicRefresh(now, DateTime.MinValue, DateTime.MinValue) == now.AddMinutes(1), "Switching regions bypassed the global limit");
Check(BearRefreshPolicy.NextPublicRefresh(now, now, DateTime.MinValue) == now.AddMinutes(5), "Same region allowed a premature refresh");
Check(BearRefreshPolicy.NextPublicRefresh(now, now, now.AddMinutes(12)) == now.AddMinutes(12), "Retry-After did not take priority");
Check(BearRefreshPolicy.UseSharedDuringBackoff("莫古力", true, now, now.AddMinutes(5)), "Explicit refresh can use the shared fallback during Bear backoff");
Check(!BearRefreshPolicy.UseSharedDuringBackoff("莫古力", false, now, now.AddMinutes(5)), "Bear backoff must not start background requests in other datacenters");
Check(!BearRefreshPolicy.UseSharedDuringBackoff("莫古力", true, now, now), "Use Bear again when its backoff expires");
Check(!BearRefreshPolicy.CanStart("莫古力", true, TimeSpan.FromSeconds(9)) && BearRefreshPolicy.CanStart("莫古力", true, TimeSpan.FromSeconds(10)), "Shared manual refresh keeps the ten-second throttle");
using (var snapshot = JsonDocument.Parse("""{"dc":"豆豆柴","source":"tracker","generated":10000,"trackerStatus":{"state":"ok"}}"""))
{
    Check(BearRefreshPolicy.IsFreshMainSite(snapshot.RootElement, "豆豆柴", 10100), "Fresh Bear remains the primary source");
    Check(!BearRefreshPolicy.IsFreshMainSite(snapshot.RootElement, "豆豆柴", 10901), "Old Bear snapshots cannot override the fallback");
    Check(!BearRefreshPolicy.IsFreshMainSite(snapshot.RootElement, "陆行鸟", 10100), "A foreign datacenter cannot provide Bear timers");
}
using (var stale = JsonDocument.Parse("""{"dc":"豆豆柴","source":"tracker","generated":10000,"trackerStatus":{"state":"stale"}}"""))
    Check(!BearRefreshPolicy.IsFreshMainSite(stale.RootElement, "豆豆柴", 10100), "A failed upstream snapshot requires fallback even before its timestamp expires");
using (var fallback = JsonDocument.Parse("""{"dc":"豆豆柴","source":"nest","generated":10000,"trackerStatus":{"state":"ok"}}"""))
    Check(!BearRefreshPolicy.IsFreshMainSite(fallback.RootElement, "豆豆柴", 10100), "Nest is never accepted as an authoritative Bear response");
Console.WriteLine($"PASS: {checks} checks for batch contract, completeness, traffic, session reuse, cancellation and retry limits.");

if (args.Contains("--live"))
{
    using var data = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "srank_data.json")));
    using var client = new BearBulkClient();
    using var legacy = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
    legacy.DefaultRequestHeaders.Referrer = new Uri("https://tracker.beartoolkit.com/srank");
    foreach (var dc in data.RootElement.GetProperty("dcs").EnumerateArray())
    {
        string name = dc.GetProperty("dc").GetString()!;
        if (name == "豆豆柴") continue;
        var known = dc.GetProperty("hunts").EnumerateArray().Select(x => x.GetProperty("en").GetString()!).Distinct().ToArray();
        var selectedWorlds = dc.GetProperty("worlds").EnumerateArray().Select(x => x.GetString()!).ToArray();
        var watch = Stopwatch.StartNew();
        var result = await client.FetchAsync(known, selectedWorlds, default);
        long milliseconds = watch.ElapsedMilliseconds;
        int expected = known.Length * selectedWorlds.Length;
        Check(result.Count == expected, $"Incomplete live batch for {name}: {result.Count}/{expected}");
        var normal = result.Where(x => !x.Value.Maintenance && x.Value.Timestamp > 0).Take(4).ToArray();
        watch.Restart();
        await Parallel.ForEachAsync(normal, new ParallelOptions { MaxDegreeOfParallelism = 2 }, async (entry, token) =>
        {
            string[] pair = entry.Key.Split('|');
            using var body = new StringContent(JsonSerializer.Serialize(new { HuntName = pair[0], WorldName = pair[1] }), Encoding.UTF8, "application/json");
            using var response = await legacy.PostAsync("https://tracker.beartoolkit.com/api/getHuntInfo", body, token);
            response.EnsureSuccessStatusCode();
            using var history = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
            double latest = BearRefreshPolicy.LatestKill(history.RootElement);
            if (Math.Abs(latest - entry.Value.Timestamp) > 1) throw new Exception($"Batch/history disagree for {name}/{entry.Key}");
        });
        Console.WriteLine($"LIVE: {name}: {result.Count}/{expected} pairs in {milliseconds}ms; 4 legacy samples (2 concurrent) in {watch.ElapsedMilliseconds}ms; all timestamps match.");
    }
}

void Check(bool success, string message)
{
    checks++;
    if (!success) throw new Exception(message);
}
async Task Throws<T>(Func<Task> action) where T : Exception
{
    try { await action(); }
    catch (T) { checks++; return; }
    throw new Exception($"Expected {typeof(T).Name}");
}
static HttpResponseMessage Response(string content, HttpStatusCode status = HttpStatusCode.OK)
    => new(status) { Content = new StringContent(content) };

sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    internal int GetCount, PostCount;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method == HttpMethod.Get) GetCount++; else PostCount++;
        return send(request, cancellationToken);
    }
}
