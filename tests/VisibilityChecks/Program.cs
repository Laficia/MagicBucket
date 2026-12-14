using SrankFlag;
using System.Text.Json;

string root = Path.Combine(Path.GetTempPath(), "MagicBucket-visibility-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
int checks = 0;
void Check(bool value, string message)
{
    checks++;
    if (!value) throw new Exception(message);
}
try
{
    var store = new HuntVisibility(root);
    Check(store.Hidden.Count == 0, "A new install hid hunts by default");
    store.Hide("Narrow-rift");
    store.Hide("Narrow-rift");
    store.Hide("");
    store.Hide("Safat");
    Check(store.Hidden.Count == 2, "Hidden kinds duplicated");
    var restarted = new HuntVisibility(root);
    Check(restarted.IsHidden("Narrow-rift") && restarted.IsHidden("Safat"), "Hidden kinds were lost after reload");
    // Kind keys must suppress every server/DC record, rather than one row key.
    (string En, string World)[] rows = [("Narrow-rift", "水晶塔"), ("Narrow-rift", "红玉海"), ("Safat", "白金幻象"), ("Brontes", "红玉海")];
    Check(rows.Where(row => !restarted.IsHidden(row.En)).Count() == 1, "A hidden kind leaked through another server");
    restarted.Restore("Narrow-rift");
    var restored = new HuntVisibility(root);
    Check(!restored.IsHidden("Narrow-rift") && restored.IsHidden("Safat"), "Restoring one kind changed another");
    Check(rows.Where(row => !restored.IsHidden(row.En)).Count() == 3, "Restoring did not release all server rows");
    restored.RestoreAll();
    Check(new HuntVisibility(root).Hidden.Count == 0, "Restore all did not persist");
    string blocker = Path.Combine(root, "blocked-directory");
    File.WriteAllText(blocker, "keep");
    var blocked = new HuntVisibility(blocker);
    bool failed = false;
    try { blocked.Hide("Safat"); } catch (IOException) { failed = true; }
    Check(failed && !blocked.IsHidden("Safat"), "A failed save was reported as hidden in memory");
    Check(File.ReadAllText(blocker) == "keep", "Failed save overwrote a different file");
    int warnings = 0;
    File.WriteAllText(Path.Combine(root, "hidden_hunts.json"), "broken JSON");
    Check(new HuntVisibility(root, _ => warnings++).Hidden.Count == 0 && warnings == 1, "Corrupt settings did not produce a bounded warning");
    File.WriteAllText(Path.Combine(root, "hidden_hunts.json"), JsonSerializer.Serialize(new string?[] { "Safat", null, "", "Safat" }));
    Check(new HuntVisibility(root).Hidden.Count == 1, "Old/invalid entries broke loading");
    var filters = new MainFilters();
    string[] available = ["太阳海岸", "银泪湖", "水晶塔"];
    filters.Load(null, available);
    Check(filters.OnlyOpen && filters.WorldCount == 3 && filters.PatchChecked("ALL"), "Initial filters");
    filters.ToggleWorld("银泪湖");
    filters.SelectPatch("ARR", exclusive: false);
    filters.SelectPatch("HW", exclusive: false);
    Check(!filters.IncludesWorld("银泪湖") && filters.PatchChecked("HW") && filters.PatchChecked("ARR"), "Left clicks allow multi-select");
    filters.SelectPatch("HW", exclusive: true);
    Check(!filters.PatchChecked("ALL") && !filters.PatchChecked("ARR") && filters.PatchChecked("HW"), "Right click selects only one patch");
    filters.SelectPatch("ALL", exclusive: true);
    filters.SetSearch("sAfAt");
    Check(filters.Matches("ARR", "萨法特", "Safat", "库尔札斯中央高地"), "Case insensitive search");
    filters.SelectPatch("HW", exclusive: false);
    Check(!filters.Matches("ARR", "萨法特", "Safat", "库尔札斯中央高地"), "Patch and search are combined");
    filters.ToggleOpen();
    filters.SetWorlds([]);
    string savedFilters = JsonSerializer.Serialize(filters.Capture());
    filters.Load(null, ["另一大区"]);
    Check(filters.IncludesWorld("另一大区") && filters.Search == "" && filters.OnlyOpen, "Per-DC defaults");
    filters.Load(JsonSerializer.Deserialize<DcFilter>(savedFilters), available);
    Check(filters.WorldCount == 0 && !filters.OnlyOpen && filters.Search == "sAfAt" && filters.PatchChecked("HW"), "Empty selection, patch, text and gate survive switching and restart");
    filters.Load(JsonSerializer.Deserialize<DcFilter>("""{"worldsSet":true,"worlds":["水晶塔","不存在"],"patches":null,"search":null}"""), available);
    Check(filters.WorldCount == 1 && filters.IncludesWorld("水晶塔") && filters.PatchChecked("ALL") && filters.Search == "", "Migrate old filters and ignore worlds in a different DC");
    string[] dcs = ["豆豆柴", "莫古力", "猫小胖", "陆行鸟"];
    var first = BoardDcs.Restore(dcs, null, "陆行鸟");
    Check(first.SequenceEqual(["陆行鸟"]), "Old single DC prefs must still load");
    var both = BoardDcs.Toggle(dcs, first, "豆豆柴");
    Check(both.SequenceEqual(["豆豆柴", "陆行鸟"]), "Add a second DC without replacing the first");
    Check(BoardDcs.Toggle(dcs, both, "陆行鸟").SequenceEqual(["豆豆柴"]), "Remove a DC");
    Check(BoardDcs.Toggle(dcs, first, "陆行鸟").SequenceEqual(first), "Keep at least one DC selected");
    Check(BoardDcs.Restore(dcs, JsonSerializer.Deserialize<string[]>(JsonSerializer.Serialize(both)), "莫古力").SequenceEqual(both), "Restore the whole selection");
    Check(BoardDcs.Restore(dcs, ["已撤销", "豆豆柴", "豆豆柴"], "莫古力").SequenceEqual(["豆豆柴"]), "Ignore invalid saved DCs and duplicates");
    Check(BoardDcs.Parse(dcs, ["全区"], null).SequenceEqual(dcs) && BoardDcs.Parse(dcs, ["ALL"], null).SequenceEqual(dcs), "Select all four");
    Check(BoardDcs.Parse(dcs, ["CURRENT"], "猫小胖").SequenceEqual(["猫小胖"]), "Only the local DC");
    Check(BoardDcs.Parse(dcs, ["CURRENT"], null).Length == 0 && BoardDcs.Parse(dcs, ["豆豆柴", "未知"], null).Length == 0, "Reject unavailable or invalid commands atomically");
    Check(BoardDcs.Parse(dcs, ["陆行鸟、豆豆柴"], null).SequenceEqual(both) && BoardDcs.Parse(dcs, ["豆豆柴", "陆行鸟"], null).SequenceEqual(both), "Multi-DC commands have stable keys");
    string[] servers = Enumerable.Range(1, 28).Select(i => "服" + i).ToArray();
    filters.Load(null, servers);
    filters.ToggleWorld(servers[27]);
    var multi = filters.Capture();
    Check(filters.WorldCount == 27 && !filters.IncludesWorld(servers[27]), "The 28th server is independently selectable");
    filters.Load(multi, servers[..5]);
    Check(filters.WorldCount == 5 && !filters.IncludesWorld(servers[6]), "Deselecting a DC cannot leak hidden worlds");
    filters.Load(multi, servers);
    Check(filters.WorldCount == 27 && !filters.IncludesWorld(servers[27]), "Restore a multi-DC world selection");
    Plugin.CheckPresentation(Check);
    Console.WriteLine($"PASS: {checks} visibility persistence and presentation lifecycle checks.");
}
finally
{
    // Only this newly created unique test directory is removed.
    string resolved = Path.GetFullPath(root);
    if (Path.GetDirectoryName(resolved) == Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) &&
        Path.GetFileName(resolved).StartsWith("MagicBucket-visibility-", StringComparison.Ordinal))
        Directory.Delete(resolved, true);
}
