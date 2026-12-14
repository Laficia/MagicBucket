using System.Net;
using System.Text.Json;
using SrankFlag;

int checks = 0;
void Check(bool condition, string message)
{
    checks++;
    if (!condition) throw new InvalidOperationException(message);
}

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
Check(!spawn.Killed(99709) && spawn.Killed(99710), "Kill tolerance");
var interval = TimeSpan.FromMinutes(1);
var pending = new TaskCompletionSource();
Check(!BearRefreshPolicy.CanPoll("豆豆柴", pending.Task, interval, interval), "No overlapping polls");
pending.SetResult();
Check(!BearRefreshPolicy.CanPoll("豆豆柴", pending.Task, interval - TimeSpan.FromSeconds(1), interval), "An HTTP failure must not bypass throttling");
Check(BearRefreshPolicy.CanPoll("豆豆柴", pending.Task, interval, interval), "Completed request must not prevent the next poll");
Check(BearRefreshPolicy.CanPoll("豆豆柴", Task.FromCanceled(new CancellationToken(true)), interval, interval), "Cancelled request must not stall polling");

const string tracker = """
{"dc":"莫古力","source":"tracker","generated":10000,
 "trackerStatus":{"state":"partial","lastSuccessAt":9990},
 "live":{"白银乡":{"Nandi":[[1,5000,false],[2,6500,true],[1,10006,false]],
                  "Safat":[[1,5555,true],[1,5556,false]],"Unknown":[[1,2000,false]]},
         "水晶塔":{"Nandi":[[1,8000,false]]}}}
""";
const string nest = """
{"dc":"莫古力","source":"nest","generated":10000,
 "trackerStatus":{"state":"ok","lastSuccessAt":10000},
 "live":{"白银乡":{"Nandi":[[1,5000,true],[2,6500,false]],"Safat":[[1,6000,true]]}},
 "trackerMeta":{"白银乡":{"Nandi":[
   {"line":2,"windowStart":23000,"windowEnd":24000,"lastDeathTime":6500,"anchorType":"kill","isMaint":false,"source":"nest"},
   {"line":1,"windowStart":12000,"windowEnd":13000,"lastDeathTime":4000,"anchorType":"reboot","isMaint":true,"source":"nest"}],
   "Safat":[{"line":1,"windowStart":15000,"windowEnd":16000,"lastDeathTime":0,"anchorType":"reboot","isMaint":true,"source":"nest"}]}}}
""";

MainSiteTimers Read(string json, double now = 10100, string dc = "莫古力")
{
    using var data = JsonDocument.Parse(json);
    return MainSiteTimers.Parse(data.RootElement, dc, ["白银乡"], ["Nandi", "Safat"], now);
}
bool Invalid(string json, double now = 10100, string dc = "莫古力")
{
    try { Read(json, now, dc); return false; }
    catch (InvalidDataException) { return true; }
}

var primary = Read(tracker);
Check(!primary.Nest && primary.Observed == 9990 && primary.Rows.Count == 2, "Exclude foreign worlds and hunts");
Check(primary.Rows["Nandi|白银乡"] == new MainSiteTimers.Row(6500, true), "Latest non-future maintenance");
Check(primary.Rows["Safat|白银乡"] == new MainSiteTimers.Row(5556, false), "New kill supersedes maintenance");
Check(Invalid(tracker, 10891) && !Invalid(tracker, 10890), "Age uses both generation and success timestamps");
Check(Invalid(tracker, 9994) && Invalid(tracker.Replace("partial", "failed")), "Reject future and failed responses");
Check(Invalid(tracker, dc:"豆豆柴") && Invalid(tracker.Replace("tracker", "untrusted")), "Reject foreign DC and source");
Check(Invalid(tracker.Replace("lastSuccessAt", "missing")), "New wrapper cannot revive stale data");
Check(Read("""{"dc":"莫古力","source":"unavailable"}""").Rows.Count == 0, "Unavailable source supplies no open timers");
var alternate = Read(nest);
Check(alternate.Nest && alternate.Rows.Count == 2 && alternate.Rows["Nandi|白银乡"] == new MainSiteTimers.Row(6500, false, 23000, 24000), "Use the exact line window");
Check(alternate.Rows["Safat|白银乡"] == new MainSiteTimers.Row(6000, true, 15000, 16000), "Reboot anchor is not a kill");
Check(!Read(nest.Replace("23000", "25000")).Rows.ContainsKey("Nandi|白银乡"), "Malformed newest window cannot revive an old line");
Check(!Read(nest.Replace("6500,false", "6800,false")).Rows.ContainsKey("Nandi|白银乡"), "Reject mismatched cycles");
Check(Read(nest.Replace("trackerMeta", "missing")).Rows.Count == 0, "No local gate approximation on missing Nest metadata");
Check(Invalid(nest, 10721) && !Invalid(nest, 10720), "Nest expires earlier than tracker");
var exact = alternate.Rows["Nandi|白银乡"];
Check(exact.Gate(23500, 23500, 0, 10, 6, [4, 2]) == ("open", 500, 50, 23000), "Use the supplied window instead of local cooldowns");
Check(exact.Gate(23500, 23500, 6600, 10, 6, [4, 2]).State == "unknown", "Maintenance invalidates the old Nest window");
Check(exact.Gate(23500, 24221, 0, 10, 6, [4, 2]).State == "unknown", "Do not display expired Nest gates");
Check(primary.Rows["Nandi|白银乡"].Gate(10000, 10100, 0, 10, 6, [4, 2]).OpensAt == 20900, "Use maintenance cooldown");
Check(primary.Rows["Safat|白银乡"].Gate(10000, 10100, 6000, 10, 6, [4, 2]).OpensAt == 20400, "A newer main-site restart wins");
Check(primary.Rows["Safat|白银乡"].Gate(10000, 10901, 0, 10, 6, [4, 2]).State == "unknown", "Expire tracker data even on network failure");
Check(default(MainSiteTimers.Row).Gate(10000, 10100, 6000, 10, 6, [4, 2]).State == "unknown", "Missing data cannot become an open timer");
Check(!BearRefreshPolicy.CanPoll("unknown", null, interval, interval), "Unknown DC must not start polling");

using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "srank_data.json")));
var centers = catalog.RootElement.GetProperty("dcs").EnumerateArray().ToArray();
Check(centers.Length == 4, "Four data centers required");
using var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All })
    { Timeout = TimeSpan.FromSeconds(20) };
foreach (var center in centers)
{
    string dc = center.GetProperty("dc").GetString()!;
    var worlds = center.GetProperty("worlds").EnumerateArray().Select(w => w.GetString()!).ToArray();
    var hunts = center.GetProperty("hunts").EnumerateArray().Select(h => h.GetProperty("en").GetString()!).ToArray();
    Check(BearRefreshPolicy.CanPoll(dc, null, interval, interval), "All DCs can refresh");
    int requests = 0;
    using var fake = new HttpClient(new FakeHandler((request, token) =>
    {
        requests++;
        Check(request.Method == HttpMethod.Get && request.RequestUri!.AbsoluteUri ==
            "https://119.29.119.179/api/live?dc=" + Uri.EscapeDataString(dc), "Exclusive main-site GET");
        string stamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        string response = tracker.Replace("莫古力", dc).Replace("白银乡", worlds[0]).Replace("10000", stamp).Replace("9990", stamp);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response) });
    }));
    var result = await MainSiteTimers.Fetch(fake, dc, worlds, hunts, CancellationToken.None);
    Check(requests == 1 && result.Rows.ContainsKey("Nandi|" + worlds[0]), "One shared response per DC");

    if (args.Contains("--live"))
    {
        var actual = await MainSiteTimers.Fetch(client, dc, worlds, hunts, CancellationToken.None);
        Console.WriteLine($"{dc}: {worlds.Length} worlds, {actual.Rows.Count}/{worlds.Length * hunts.Length} timers, source " +
            (actual.Observed == 0 ? "unavailable" : actual.Nest ? "nest" : "tracker"));
        Check(actual.Rows.Count > 0, "No fresh live data for " + dc);
    }
}
using (var failure = new HttpClient(new FakeHandler((request, token) =>
    Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)))))
{
    try { await MainSiteTimers.Fetch(failure, "陆行鸟", [], [], CancellationToken.None); Check(false, "Server error ignored"); }
    catch (HttpRequestException ex) { Check(ex.StatusCode == HttpStatusCode.TooManyRequests, "Preserve the main-site HTTP status"); }
}
Console.WriteLine($"PASS: {checks} Srank timer, board, freshness, source and routing checks.");

sealed class FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
}
