using SrankFlag;
using System.Text;
using System.Text.Json;

int checks = 0;
void Check(bool ok, string why) { checks++; if (!ok) throw new Exception(why); }
static bool Rejects(Func<string> send)
{
    try { _ = send(); return false; } catch (ArgumentException) { return true; }
}
static bool TryRead(string json, out RelayInbound message) => SpawnRelayProtocol.TryRead(Encoding.UTF8.GetBytes(json), out message);
var scope = new RelayScope(123, 621, 2);
var prefFile = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "spawn_assist.json");
try
{
    var fresh = AssistPreferences.Load(prefFile);
    Check(fresh.Share && fresh.CountEvents && !fresh.Nearby, "fresh default or existing count preferences changed");
    fresh.Save(prefFile);
    File.WriteAllText(prefFile, """{"Nearby":true,"CountEvents":false}""");
    var legacy = AssistPreferences.Load(prefFile);
    Check(legacy.Share && legacy.Nearby && !legacy.CountEvents, "legacy file without Share lost the new default or unrelated settings");
    File.WriteAllText(prefFile, """{"Share":false}""");
    Check(!AssistPreferences.Load(prefFile).Share, "saved opt-out was overwritten");
    (legacy with { Share = false }).Save(prefFile);
    Check(AssistPreferences.Load(prefFile) == legacy with { Share = false }, "disabled choice was not durable");
    (legacy with { Share = true }).Save(prefFile);
    Check(AssistPreferences.Load(prefFile).Share, "a later opt-in did not persist");
    File.WriteAllText(prefFile, "{bad");
    try { _ = AssistPreferences.Load(prefFile); Check(false, "invalid preferences silently enabled sharing"); }
    catch (JsonException) { Check(true, "corrupt preferences reported to the caller"); }
}
finally
{
    File.Delete(prefFile);
    if (Directory.Exists(Path.GetDirectoryName(prefFile))) Directory.Delete(Path.GetDirectoryName(prefFile)!);
}
const long time = 1_770_000_000;
var delta = JsonDocument.Parse(SpawnRelayProtocol.AddData(scope, 0, true, time)).RootElement;
Check(delta.GetProperty("Type").GetString() == "AddData" && delta.GetProperty("Data").GetProperty("0").GetInt32() == 1 &&
    delta.GetProperty("IsItem").GetBoolean() && delta.GetProperty("StartTime").GetInt64() == time &&
    delta.GetProperty("InstanceId").GetUInt32() == 2, "discard uses the zero item key and a single event at its original start time");
Check(Rejects(() => SpawnRelayProtocol.AddData(scope, 44091, true, time)) &&
    Rejects(() => SpawnRelayProtocol.AddData(scope, 0, false, time)), "scope/type mismatch must not leak");
Check(Rejects(() => SpawnRelayProtocol.AddData(scope with { TerritoryId = 1190 }, 0, false, time)), "local-only manual FATE");
Check(SpawnRelayProtocol.SupportsCounter(959, 10461, false) && SpawnRelayProtocol.SupportsCounter(1191, 44091, true), "NPC / item supported");
foreach (bool failure in new[] { false, true })
{
    var attempt = JsonDocument.Parse(SpawnRelayProtocol.Attempt(scope, failure)).RootElement;
    Check(attempt.GetProperty("Type").GetString() == "ggnore" && attempt.GetProperty("Failed").GetBoolean() == failure &&
        attempt.GetProperty("Names").GetArrayLength() == 0, "attempt shape and anonymity");
}
Check(Rejects(() => SpawnRelayProtocol.Attempt(scope with { TerritoryId = 960 }, true)), "no special participant uploads");
var snapshot = new RelayTrackerSnapshot(123, 621, 2, time, new Dictionary<uint, int> { [0] = 7 });
var resumed = JsonDocument.Parse(SpawnRelayProtocol.NewConnection(scope, [snapshot])).RootElement;
Check(resumed.GetProperty("Type").GetString() == "NewConnection" && resumed.GetProperty("Trackers")[0].GetProperty("Data").GetProperty("0").GetInt32() == 7,
    "reconnect carries absolute personal counts rather than another increment");
Check(Rejects(() => SpawnRelayProtocol.NewConnection(scope, [snapshot with { TerritoryId = 960 }])), "unsupported reconnect scopes");
var request = JsonDocument.Parse(SpawnRelayProtocol.GetTrackerList(["服务器甲", "服务器乙", "服务器甲"])).RootElement;
Check(request.GetProperty("ServerList").GetArrayLength() == 2 && request.GetProperty("WorldId").GetInt32() == 0,
    "tracker list uses selected worlds and the upstream default location");
Check(TryRead("""{"type":"Counter","WorldId":123,"TerritoryId":621,"InstanceId":2,"Time":1770000000,"Counter":{"0":21}}""",
    out var count) && count.Scope == scope && count.Counter[0] == 21, "server snapshot is 21, not +21");
Check(TryRead("""{"Type":"TrackerList","TrackerData":[{"WorldId":123,"TerritoryId":621,"InstanceId":3,"CounterData":{"0":31},"LastUpdateTime":1770000000}]}""",
    out var list) && list.TrackerData[0].Scope == (scope with {InstanceId=3}) && list.TrackerData[0].CounterData[0] == 31, "tracker list has independent scope and timestamps");
Check(TryRead("""{"Type":"Attempt","WorldId":123,"TerritoryId":621,"InstanceId":2,"Failed":true,"StartPercent":10.0,"Percent":20.0}""",
    out var shortAttempt) && shortAttempt.Failed && shortAttempt.StartPercent == 10, "short attempt does not require a result timestamp");
Check(TryRead("""{"Type":"ggnore","WorldId":123,"TerritoryId":621,"InstanceId":2,"Time":1770000000,"Failed":false,"Total":21,"Counter":{"0":21},"UserCounter":[{"UserName":"测试","TotalCount":21,"Counter":{"0":21}}],"HasResult":true,"ExpectMinTime":1769999900,"ExpectMaxTime":1770000500}""",
    out var result) && result.UserCounter[0].TotalCount == 21 && result.ExpectMinTime == 1769999900, "detailed result with individual counts and epoch seconds");
foreach (var invalid in new[] { "null", "[]", "{", """{"Type":"?"}""", """{"Type":"TrackerList","TrackerData":null}""",
    """{"Type":"TrackerList","TrackerData":[null]}""", """{"Type":"Attempt","WorldId":123,"TerritoryId":621}""",
    """{"Type":"Counter","WorldId":123,"TerritoryId":621,"Time":1770000000000,"Counter":{"0":12}}""",
    """{"Type":"Counter","WorldId":123,"TerritoryId":621,"Time":1770000000,"Counter":{"0":-1}}""",
    """{"Type":"ggnore","WorldId":123,"TerritoryId":621,"InstanceId":10,"Failed":false,"Time":1770000000}""" })
    Check(!TryRead(invalid, out _), "invalid packet accepted: " + invalid);
byte[] invalidUtf8 = Encoding.UTF8.GetBytes("""{"Type":"Broadcast","Message":"!"}""");
invalidUtf8[^3] = 0xff;
Check(!SpawnRelayProtocol.TryRead(invalidUtf8, out _), "invalid UTF-8 accepted");
Check(!SpawnRelayProtocol.TryRead(new byte[SpawnRelayProtocol.MaxMessageBytes + 1], out _), "oversized message accepted");

// A full snapshot and a live update can arrive in either order.
static SpawnRelayRound? Merge(SpawnRelayRound? old, int value, long start, long seen, uint subject = 3540) =>
    SpawnRelayRound.Merge(old, 402, new Dictionary<uint, int> { [subject] = value }, start, seen);
var fromList = Merge(null, 40, 0, time)!;
var live = Merge(fromList, 41, time - 10, time + 1)!;
Check(live == fromList && live.Counts[3540] == 41, "a live packet should identify an existing list round");
Check(Merge(live, 20, time - 10, time + 2) == live && live.Counts[3540] == 41, "out-of-order snapshot reduced a count");
Check(Merge(live, 5, 0, time, 3556) == live && live.Counts[3556] == 5, "same round list lost another subject");
var current = Merge(live, 1, time + 3, time + 3)!;
Check(current != live && current.Counts.Count == 1 && current.Counts[3540] == 1,
    "new round kept counts or pending confirmation identity");
Check(Merge(current, 46, 0, time + 2) == current && Merge(current, 49, time - 10, time + 5) == current &&
    current.Counts[3540] == 1 && current.Seen == time + 3, "stale list or live update leaked into a new round");
var listOnly = Merge(null, 40, 0, time)!;
var nextRound = Merge(listOnly, 1, time + 1, time + 1)!;
Check(nextRound != listOnly && nextRound.Counts[3540] == 1, "expired list snapshot contaminated a later live round");
Check(Merge(null, 8, time, time, 113) == null && Merge(current, 8, time + 4, time + 4, 113) == current &&
    current.Seen == time + 3, "unsupported subject created or refreshed a shared round");
Console.WriteLine($"PASS: {checks} offline v5 relay protocol checks.");
