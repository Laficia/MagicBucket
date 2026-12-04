using SrankFlag;

int checks = 0;
void Check(bool pass, string failure)
{
    if (!pass) throw new InvalidOperationException(failure);
    checks++;
}
var territory = new CounterScope("水晶塔", 402, 1);
var otherWorld = territory with { World = "红玉海" };
var otherLine = territory with { Instance = 2 };
var census = new WeeEaCensus(new(100, 0, 200), includeOwners: true);
census.Observe(new(106, 900, 208), 423, null, 11);
census.Observe(new(100, 95, 190), 423, null, 11);
Check(census.WeeEaCount == 2, "10-unit horizontal boundary or repeated owner lost a companion");
census.Observe(new(106.01f, 0, 208), 423, null, 12);
census.Observe(new(float.NaN, 0, 200), 423, null, 12);
Check(census.WeeEaCount == 2, "out-of-range or invalid position counted");
census.Observe(new(100, 0, 200), 0, "小异亚", 999);
census.Observe(new(100, 0, 200), 423, null, 0xE0000000);
census.Observe(new(100, 0, 200), 423, null, 0);
census.Observe(new(100, 0, 200), 0, "其他随从", 13);
census.Observe(new(106, 0, 208), 424, "小异亚", 14);
census.Observe(new(100, 0, 210.01f), 424, null, 15);
var ownerLookups = new List<uint>();
var knownOwners = census.KnownOwners(id => { ownerLookups.Add(id); return id == 11 ? "甲@水晶塔" : null; });
Check(census.WeeEaCount == 5 && census.OtherCount == 2 && knownOwners.SequenceEqual(["甲@水晶塔"]),
    "entity counts depend on owners or unknown BaseId ignored localized fallback");
Check(ownerLookups.Order().SequenceEqual([11u, 999u]), "looked up duplicate, sentinel or irrelevant owner IDs");
var countsOnly = new WeeEaCensus(default, includeOwners: false);
countsOnly.Observe(default, 423, null, 11);
Check(countsOnly.KnownOwners(_ => throw new Exception("automatic census inspected player names")).Count == 0
    && countsOnly.WeeEaCount == 1 && countsOnly.OtherCount == 0, "owners collected for automatic UI count");
var clock = DateTimeOffset.Parse("2026-12-05T10:00:00Z");
var root = Directory.CreateTempSubdirectory("MagicBucket-trigger-");
try
{
    var warn = new List<string>();
    var store = new TriggerCounterStore(root.FullName, warn.Add, () => clock);
    Check(CounterRules.Match(402, CounterEventKind.Kill, 3540, 1)?.Key == "chimera", "wrong kill mapping");
    Check(CounterRules.Match(147, CounterEventKind.Kill, 3540, 1) == null, "same mob in wrong map credited");
    Check(CounterRules.Match(398, CounterEventKind.Manual, 1, 1) == null, "manual FATE generated automatically");
    Check(CounterItemLog.Match(621, 720, 27759, 100)?.Key == "trash", "discard a stack counts one action");
    Check(CounterItemLog.Match(621, 9930, 27759, 100) == null, "inventory overflow credited as discard");
    Check(CounterItemLog.Match(961, 720, 36256, 4) == null && CounterItemLog.Match(961, 720, 36256, 6) == null
        && CounterItemLog.Match(961, 720, 36256, 5)?.Key == "bird-eggs", "discard stack constraint lost");
    Check(CounterItemLog.Match(1189, 720, 7767, 50)?.Key == "fishmeal" && CounterItemLog.Match(1189, 720, 7768, 50) == null, "discard subject wrong");
    Check(CounterItemLog.Match(814, 1050, 27759, 15)?.Key == "cotton" && CounterItemLog.Match(814, 1049, 1_027_759, 1)?.Key == "cotton", "gather message not matched");
    Check(CounterItemLog.Match(1191, 1157, 44091, 3) == null && CounterItemLog.Match(1191, 1157, 1_044_091, 3)?.Key == "steak", "NQ/HQ mixup");
    Check(!store.Adjust(territory with { Instance = -1 }, "chimera", 1) && !store.Adjust(territory, "cotton", 1), "uncertain location or wrong map credited");
    store.Adjust(territory, "chimera", 10);
    store.Adjust(territory, "hydra", 11);
    store.Adjust(otherLine, "chimera", 3);
    store.Adjust(otherWorld, "chimera", 5);
    Check(store.Scopes.Count == 3 && store.Get(territory, "chimera") == 10, "world/instance counts merged");
    clock = clock.AddSeconds(6);
    store.Tick();
    var restart = new TriggerCounterStore(root.FullName, warn.Add, () => clock);
    Check(restart.Get(otherWorld, "chimera") == 5, "reload lost counts");
    restart.Adjust(otherLine, "chimera", -90);
    Check(restart.Get(otherLine, "chimera") == 0 && !restart.Scopes.Contains(otherLine), "negative or empty scope retained");
    restart.Reset(territory, "Minhocao");
    Check(restart.Get(territory, "hydra") == 11, "wrong hunt cleared");
    restart.Reset(territory, "Leucrotta");
    Check(restart.Get(territory, "chimera") == 0 && restart.Get(territory, "hydra") == 0 && restart.Get(otherWorld, "chimera") == 5, "reset crossed scopes");
    clock = clock.AddMinutes(44);
    restart.Adjust(otherLine, "chimera", 1);
    clock = clock.AddMinutes(1);
    Check(restart.Get(otherWorld, "chimera") == 0 && restart.Get(otherLine, "chimera") == 1, "expiry not isolated");
    restart.Tick();
    restart.Flush();
    Check(new TriggerCounterStore(root.FullName, warn.Add, () => clock).Scopes.SequenceEqual([otherLine]), "expired archive persisted");
    Check(warn.Count == 0, "unexpected persistence warning");
    Console.WriteLine($"PASS: {checks} nearby minion census, trigger rules, scope, persistence, reset and expiry checks.");
}
finally
{
    root.Delete(true);
}
