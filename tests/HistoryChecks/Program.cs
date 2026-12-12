using System.Text.Json;
using System.Text.Json.Serialization;
using SrankFlag;

var directory = Directory.CreateTempSubdirectory("MagicBucket-HistoryChecks-");
try
{
    var path = Path.Combine(directory.FullName, "srank_history.json");
    var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } };
    var fixture = Enumerable.Range(1, 495).Select(i => Record(i)).ToList();
    fixture.Add(Record(411, offset: 1));
    fixture.Add(Record(495, offset: 15));
    fixture.Add(Record(495, offset: 15, server: "红茶川"));
    fixture.Add(Record(495, offset: 15, type: HistoryEventType.Spawn));
    fixture.Add(Record(495, offset: 15, source: HistorySource.Sonar));
    File.WriteAllText(path, JsonSerializer.Serialize(fixture, options));

    var logs = new List<string>();
    var history = new SrankHistory(directory.FullName, logs.Add);
    var saved = JsonSerializer.Deserialize<List<HistoryRecord>>(File.ReadAllText(path), options)!;
    Check(saved.Count == 100 && saved[^1].MonsterName == "S399", "migrated file keeps 100 newest distinct events");
    Check(saved.Count(r => r.EventTime == 49500 + 15) == 4 && saved.All(r => r.EventTime != 49500),
        "15-second duplicates keep newest, with separate server, source and event type");
    Check(saved.Any(r => r.EventTime == 41101) && saved.All(r => r.EventTime != 41100), "older duplicate removed");
    Check(saved.Select(r => r.EventTime).SequenceEqual(saved.Select(r => r.EventTime).OrderDescending()), "sorted file");
    var pages = Enumerable.Range(0, 5).Select(p => history.Snapshot(HistoryFilter.All, p)).ToList();
    Check(pages.Select(p => p.Rows.Count).SequenceEqual([24, 24, 24, 24, 4]), "five complete pages");
    Check(pages.SelectMany(p => p.Rows).Select(Key).SequenceEqual(saved.Select(Key)), "page ordering matches disk");
    Check(history.Snapshot(HistoryFilter.All, -1).Page == 0 && history.Snapshot(HistoryFilter.All, 99).Page == 4,
        "clamp both page boundaries");
    Check(pages[^1].Status.Contains("第 5/5 页") && pages[^1].Status.Contains("上限 100 条"), "shared status");
    var sonar = history.Snapshot(HistoryFilter.SonarOnly, 4);
    Check(sonar.AllTotal == 100 && sonar.Total == 1 && sonar.Page == 0 && sonar.PageCount == 1, "filter then paginate");
    var timestamp = File.GetLastWriteTimeUtc(path);
    Check(!history.Add("过期报告", "银泪湖", "", HistoryEventType.Kill, HistorySource.MainSite, 39800), "ignore old replay");
    Check(!history.Add("S495", "银泪湖", "", HistoryEventType.Kill, HistorySource.MainSite, 49530), "ignore duplicate live report");
    Check(File.GetLastWriteTimeUtc(path) == timestamp, "ignored reports do not rewrite file");
    Check(history.Add("迟到的报告", "银泪湖", "", HistoryEventType.Kill, HistorySource.MainSite, 39950), "insert in time order");
    Check(history.Add("最新报告", "银泪湖", "", HistoryEventType.Kill, HistorySource.MainSite, 50000), "newest evicts oldest");
    history = new SrankHistory(directory.FullName, logs.Add);
    var first = history.Snapshot(HistoryFilter.All, 0);
    var last = history.Snapshot(HistoryFilter.All, 4);
    Check(first.Rows[0].MonsterName == "最新报告" && first.AllTotal == 100 && last.Rows[^1].MonsterName == "S400", "cap survives restart");
    history.Clear();
    var empty = history.Snapshot(HistoryFilter.All, 4);
    Check(empty.Page == 0 && empty.PageCount == 1 && empty.Rows.Count == 0 && empty.Status.Contains("上限 100 条"), "empty status");
    int writes = 0;
    var batch = new BatchedSave(() => writes++);
    using (batch.Defer())
    {
        using (batch.Defer())
            for (int i = 0; i < 300; i++) batch.Request();
        Check(writes == 0, "nested refresh cannot write early");
    }
    using (batch.Defer()) { }
    Check(writes == 1, "one write per changed refresh, no write on unchanged refresh");
    batch.Request();
    Check(writes == 2, "individual events are saved immediately");
    try
    {
        using var interrupted = batch.Defer();
        batch.Request();
        throw new OperationCanceledException();
    }
    catch (OperationCanceledException) { }
    Check(writes == 3, "a failed refresh saves accepted entries and releases its scope");
    using (history.DeferWrites())
    {
        for (int i = 1; i <= 320; i++)
            history.Add("S" + i, "银泪湖", "", HistoryEventType.Kill, HistorySource.Bear, i * 100);
        history.NoteOpenState("a", false, "目标", "银泪湖", "", 33000);
        history.NoteOpenState("a", true, "目标", "银泪湖", "", 33000);
        Check(history.Snapshot(HistoryFilter.All, 0).Total == 100, "batch visible to UI");
        Check(JsonSerializer.Deserialize<List<HistoryRecord>>(File.ReadAllText(path), options)!.Count == 0,
            "no intermediate file written during a refresh");
    }
    var after = new SrankHistory(directory.FullName, logs.Add).Snapshot(HistoryFilter.All, 0);
    Check(after.Total == 100 && after.Rows[0].EventType == HistoryEventType.Spawn && after.Rows[1].MonsterName == "S320",
        "kill and spawn saved together and newest records retained");
    Check(logs.Count == 0, string.Join(Environment.NewLine, logs));
    Console.WriteLine("S-rank history migration, retention, deduplication and paging passed.");
}
finally
{
    directory.Delete(recursive: true);
}

static HistoryRecord Record(int i, int offset = 0, string server = "银泪湖", HistoryEventType type = HistoryEventType.Kill,
    HistorySource source = HistorySource.MainSite) => new()
{
    MonsterName = $"S{i}", ServerName = server, MapName = "测试地图", EventType = type, Source = source, EventTime = i * 100 + offset
};
static (double, string, string, HistoryEventType, HistorySource) Key(HistoryRecord row) =>
    (row.EventTime, row.MonsterName, row.ServerName, row.EventType, row.Source);
static void Check(bool passed, string message)
{
    if (!passed) throw new InvalidOperationException(message);
}
