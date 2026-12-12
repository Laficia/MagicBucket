using System.Numerics;
using SrankFlag;
using System.Text.Json;

// UIColor rows 8 and 50 read from this installed CN client on 2026-11-14.
var themes = new (string Name, uint Text, uint ButtonText)[]
{
    ("Dark", 4007773695, uint.MaxValue),
    ("Light", 2102541311, uint.MaxValue),
    ("ClassicFF", uint.MaxValue, uint.MaxValue),
    ("ClearBlue", 4007773695, uint.MaxValue),
    ("ClearWhite", 2102541311, uint.MaxValue),
    ("ClearGreen", 4007773695, uint.MaxValue),
    ("Unknown2", 4007773695, uint.MaxValue),
    ("Unknown3", 2102541311, uint.MaxValue),
};
var textColors = new (string Name, Vector4 Color)[]
{
    ("body", new(.86f, .89f, .94f, 1)),
    ("hint", new(.52f, .56f, .62f, 1)),
    ("disabled", new(.42f, .45f, .50f, 1)),
    ("link", new(.30f, .82f, 1, 1)),
    ("gold", new(1, .82f, .30f, 1)),
    ("success", new(.45f, .95f, .50f, 1)),
    ("danger", new(.95f, .33f, .30f, 1)),
    ("condition-failed", new(.74f, .30f, .30f, 1)),
    ("hover", Vector4.One),
};
Vector4 stripeA = new(.12f, .15f, .21f, .85f), stripeB = new(.18f, .21f, .28f, .85f);
int checks = 0;
double minimum = double.MaxValue;
foreach (var theme in themes)
{
    var native = Unpack(theme.Text);
    bool light = NativePalette.IsLight(native);
    var panel = light ? new Vector4(.66f, .67f, .69f, 1) : new Vector4(.16f, .17f, .20f, 1);
    foreach (var color in textColors)
    {
        var text = NativePalette.Text(color.Color, native);
        foreach (var background in new[] { panel, Composite(NativePalette.Surface(stripeA, native, true), panel), Composite(NativePalette.Surface(stripeB, native, true), panel) })
        {
            double contrast = Contrast(text, background);
            minimum = Math.Min(minimum, contrast);
            Check(contrast >= 4.5, $"{theme.Name}/{color.Name}: contrast {contrast:F3}");
        }
        Check(text.W == color.Color.W, "Text opacity changed");
        Check(text.X >= 0 && text.Y >= 0 && text.Z >= 0 && text.X <= 1 && text.Y <= 1 && text.Z <= 1, "Color outside RGB bounds");
        if (color.Name == "success") Check(text.Y > text.X && text.Y > text.Z, "Success lost green hue");
        if (color.Name == "danger") Check(text.X > text.Y && text.X > text.Z, "Danger lost red hue");
    }
    // Native buttons remain dark with white text even in the Light theme.
    var buttonText = NativePalette.Text(Vector4.One, Unpack(theme.ButtonText));
    Check(buttonText == Vector4.One, "Native button text was incorrectly darkened");
    Check(NativePalette.Surface(stripeA, native, true).W == stripeA.W, "Row opacity changed");
    if (light)
        Check(NativePalette.Luminance(NativePalette.Surface(stripeA, native, true)) > .75, "History row remained dark in light theme");
}

Console.WriteLine($"PASS: {checks} checks across {themes.Length} native color-table variants; minimum reference-surface contrast {minimum:F2}:1.");

string[] states = ["open", "cd", "over", "unknown"];
Check(states.Where(s => HuntWindowDisplay.Includes(s, true)).SequenceEqual(["open","over"]), "Checked filter dropped a hunt that reached maximum respawn time");
Check(states.Where(s => HuntWindowDisplay.Includes(s, false)).SequenceEqual(["cd"]), "Unchecked filter leaked an open/expired hunt");
Check(!new[] { "cd", "unknown" }.Any(s => HuntWindowDisplay.Includes(s, true)), "Zero open hunts must produce an empty list");
Check(HuntWindowDisplay.CalculateWindow(2110, 2310, 2000) == ("cd", 110, 0), "A future provider window remains in cooldown");
Check(HuntWindowDisplay.CalculateWindow(2110, 2310, 2210) == ("open", 100, 50), "Provider range determines progress");
Check(HuntWindowDisplay.CalculateWindow(0, 2310, 2210).State == "unknown", "A missing open time does not open every server");
Check(HuntWindowDisplay.Calculate(1000,1000+42*3600-1,42,6).State=="cd","Gate opened before minimum cooldown");
Check(HuntWindowDisplay.Calculate(1000,1000+42*3600,42,6)==("open",6*3600,0),"Gate did not open at minimum cooldown");
Check(HuntWindowDisplay.Calculate(1000,1000+48*3600,42,6)==("open",0,100),"Maximum respawn time hid an open hunt");
Check(HuntWindowDisplay.Calculate(1000,1000+200*3600,42,6)==("open",0,100),"A 100% hunt vanished without a new kill");
Check(HuntWindowDisplay.Calculate(1000,1000+42*3600,42,0)==("open",0,100),"Zero-width respawn window did not reach 100%");
Check(HuntWindowDisplay.Countdown(0) == "00:00:00", "Zero countdown");
Check(HuntWindowDisplay.Countdown(.1) == "00:00:01", "Countdown announced an opening early");
Check(HuntWindowDisplay.Countdown(90061) == "25:01:01", "Multi-day countdown lost total hours");
Check(HuntWindowDisplay.Countdown(double.NaN) == "时间未知", "Invalid countdown should not be invented");
foreach (float width in new[] { 384f, 564f, 764f, 1164f, 1964f })
{
    var c = NativeWindowLayout.MainColumns(width);
    Check(c.WorldX+c.WorldWidth < c.NameX, "Server/name columns overlap");
    Check(c.NameX+c.NameWidth < c.ProgressX, "Name/timer columns overlap");
    Check(c.ProgressX+c.ProgressWidth+42 <= width+.01f, "Timer column exceeds resized window");
    var timed = NativeWindowLayout.MainColumns(width, true);
    Check(timed.NameWidth >= c.NameWidth && timed.ProgressX + timed.ProgressWidth + 42 <= width + .01f,
        "Timed rows must leave room for the probability and countdown");
    Check(Math.Abs(NativeWindowLayout.HistoryColumns(width).Sum()-width)<.01f, "History columns exceed resized window");
}
Console.WriteLine("PASS: strict open/closed filters, countdown boundaries and resized column bounds.");

// Compare the virtualized range with a full scan while scrolling through a
// mixed-height list. The header and a tall detail block can fill the viewport.
Check(NativeWindowLayout.VisibleRows([], 0, 300) == (0, 0), "An empty list bound a row");
foreach (float width in new[] { 384f, 564f, 1964f })
{
    var columns = NativeWindowLayout.MainColumns(width, true);
    var rows = new List<NativeWindowLayout.MainRow>();
    float y = 342;
    for (int index = 0; index < 376; index++)
    {
        bool triggered = index % 2 == 0;
        float timeWidth = index % 3 == 0 ? 0 : 72;
        var row = columns.PlaceRow(y, index % 5 == 0 ? 174 : 60, timeWidth, triggered);
        float edge = columns.ProgressX - (triggered ? NativeWindowLayout.BadgeSpace : 0);
        Check(row.Top == y && row.NameWidth > 0 && columns.NameX + row.NameWidth < edge, "Name overlaps badge or bar");
        if (timeWidth > 0 && !row.ClockBelow)
            Check(row.TimeX > columns.NameX + row.NameWidth && row.TimeX + row.TimeWidth < edge, "Clock overlaps name, badge or bar");
        else if (row.ClockBelow)
            Check(row.TimeX == columns.NameX && row.Height >= 45, "Wrapped clock exceeds row hit area");
        rows.Add(row);
        y = row.Bottom + (index == 102 ? 510 : 0);
    }
    Check(rows[10].ClockBelow == (width < 1000), "Long names must wrap the countdown only if needed");
    foreach (int height in new[] { 200, 720, 1530 })
    for (int position = 0; position <= y + 300; position += 37)
    {
        var (first, end) = NativeWindowLayout.VisibleRows(rows, position, height);
        int startIndex = rows.FindIndex(row => row.Bottom >= position - 56);
        int endIndex = rows.FindLastIndex(row => row.Top <= position + height + 56) + 1;
        Check(first == (startIndex < 0 ? rows.Count : startIndex) && end == endIndex, "Scrolling skipped or overlapped a row");
    }
}
Console.WriteLine("PASS: virtual row bounds for 376 hunts, trigger badges, wrapped clocks and expanded detail gaps.");
using(var referenceTimers=JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"ddb-timer-reference.json"))))
{
    var cases=referenceTimers.RootElement.GetProperty("Cases");
    Check(cases.GetArrayLength()==235,"Five-world reference lost some S ranks");
    foreach(var item in cases.EnumerateArray())
    {
        var actual=HuntWindowDisplay.Calculate(item.GetProperty("Death").GetDouble(),item.GetProperty("Now").GetDouble(),item.GetProperty("Cd").GetDouble(),item.GetProperty("Win").GetDouble());
        string expected=item.GetProperty("Expected").GetString()=="cold"?"cd":"open";
        Check(actual.State==expected&&Math.Abs(actual.Pct-item.GetProperty("Percent").GetDouble())<.00001,$"Website timer differs for {item.GetProperty("World").GetString()}/{item.GetProperty("Hunt").GetString()}");
    }
}
Console.WriteLine("PASS: all 235 豆豆柴 timers match the independent website engine, including maintenance and 100% gates.");

var reference = JsonSerializer.Deserialize<List<ForecastReference>>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"site-forecast-reference.json")))!;
foreach (var sample in reference)
{
    var actual = ConditionForecast.NextWindow(sample.En,sample.Now);
    Check(actual?.Start == sample.Start && actual?.End == sample.End,$"Website forecast differs: {sample.En} at {sample.Now}; expected {sample.Start}..{sample.End}, actual {actual?.Start}..{actual?.End}");
}
Check(ConditionClock.Evaluate(true,1000,1200,1000).Phase==ConditionPhase.Active,"Condition start must turn green immediately");
Check(ConditionClock.Evaluate(true,1000,1200,700).Phase==ConditionPhase.Soon,"Exactly five minutes must turn yellow");
Check(ConditionClock.Evaluate(true,1000,1200,699.9).Phase==ConditionPhase.Waiting,"More than five minutes must stay red");
Check(ConditionClock.Evaluate(true,1000,1200,1200).Phase==ConditionPhase.Unknown,"Expired condition must not remain green");
Check(ConditionClock.Evaluate(false,null,null,1000).Phase==ConditionPhase.Manual,"Action prerequisites must not be presented as timed/fulfilled");
Check(ConditionClock.TimerText(new(ConditionPhase.Active,61))=="条件已进入 · 剩余 00:01:01","Main detail countdown must identify the active condition");
Check(ConditionClock.TimerText(new(ConditionPhase.Soon,300),true)=="还有 00:05:00","Overlay countdown differs from main detail");
Check(ConditionClock.RangeText(0,90000)=="北京时间 01-01 08:00:00 — 01-02 09:00:00","Condition range lost the Beijing offset or end date");
var longWindow=ConditionForecast.NextWindow("Okina",18*4200);
Check(longWindow?.Start==15*4200+12*175 && longWindow?.End==15*4200+108*175,"Okina's ongoing multi-day full-moon window was lost after day two");
using(var data=JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"srank_data.json"))))
{
    var all=data.RootElement.GetProperty("dcs").EnumerateArray().SelectMany(dc=>dc.GetProperty("hunts").EnumerateArray()).Select(h=>h.GetProperty("en").GetString()!).ToHashSet();
    Check(all.All(en=>ConditionCatalog.Find(en) is {Method.Length:>0}),"A known S rank is missing its trigger conditions");
    var worlds=data.RootElement.GetProperty("dcs").EnumerateArray().SelectMany(dc=>dc.GetProperty("worlds").EnumerateArray()).Select(w=>w.GetString()!).Distinct().ToArray();
    Check(worlds.Select(ServerColors.ForWorld).Distinct().Count()==worlds.Length,"Different servers share the same color");
}
Console.WriteLine($"PASS: {reference.Count} website forecast samples, red/yellow/green boundaries, all {ConditionCatalog.All.Count} hunt definitions and distinct server colors.");

// Captured by running Bear Tracker main.95100519's pure predictSpawnCondition
// with its weather helpers offline. Each pair is the original condition's start/end.
const long bearNow = 1794657600;
var bearRanges = new (string Hunt, long Start, long End)[]
{
    ("Laideronnette", 1794752800, 1794753800), ("Mindflayer", 1794777600, 1794778125),
    ("Thousand-cast Theda", 1794658775, 1794659475), ("Zona Seeker", 1794653000, 1794658600),
    ("Croque-Mitaine", 1794659125, 1794659650), ("Croakadile", 1794709175, 1794710925),
    ("The Garlok", 1794656600, 1794660000), ("Bonnacon", 1794657200, 1794657725),
    ("Gandarewa", 1794658250, 1794658950), ("Okina", 1794708300, 1794725100),
    ("Gamma", 1794658775, 1794661400), ("Burfurlur the Canny", 1794657550, 1794658600),
    ("Kirlirger the Abhorrent", 1795588200, 1795589600)
};
var forecastRows = new MainConditionWindows(bearNow);
foreach (var (hunt, start, end) in bearRanges)
{
    bool active = bearNow >= start;
    var timer = forecastRows.BearTimer(hunt, 0);
    Check(timer.Active == active && timer.Label == HuntWindowDisplay.Countdown((active ? end : start) - bearNow),
        $"Main countdown diverged from the original Bear timer: {hunt}");
}
var supported = bearRanges.Select(row => row.Hunt).ToHashSet();
foreach (var other in ConditionCatalog.All.Where(entry => !supported.Contains(entry.En)))
    Check(forecastRows.BearTimer(other.En, 0) is { Label.Length: 0, Active: false },
        $"The original Bear tracker has no predictive countdown for {other.En}");
Check(forecastRows.BearTimer("Mindflayer", double.NaN).Label.Length == 0, "An invalid gate produced a plausible time");
const long moonStart = 1794646175, moonEnd = 1794647925;
var beforeMoon = new MainConditionWindows(moonStart - 127);
Check(beforeMoon.BearTimer("Mindflayer", 0) == new MainConditionTimer("00:02:07", false)
    && beforeMoon.Detail("Mindflayer", 0).Phase == ConditionPhase.Waiting,
    "The last five minutes must use the waiting color and a second-resolution countdown");
Check(beforeMoon.BearTimer("Mindflayer", moonStart + 500) == new MainConditionTimer("00:10:27", false),
    "A late gate did not postpone this world's opportunity");
Check(new MainConditionWindows(moonStart + 500).BearTimer("Mindflayer", moonStart + 500) == new MainConditionTimer("00:20:50", true),
    "An open window did not count down to the end in green");
Check(beforeMoon.BearTimer("Mindflayer", moonEnd).Label != beforeMoon.BearTimer("Mindflayer", 0).Label,
    "An exclusive end was treated as another world's usable time");
Check(new MainConditionWindows(1794643726).BearTimer("Mindflayer", 0) == new MainConditionTimer("00:40:49", false),
    "Bear's first new-moon morning lasted beyond ET 03:00");
Check(new MainConditionWindows(1794643726).Detail("Mindflayer", 0).Phase == ConditionPhase.Waiting
    && ConditionForecast.NextWindow("Mindflayer", 1794643726)?.Start <= 1794643726,
    "Main details and compact timer must share Bear's window, with the subscription forecast staying independent");
Check(new MainConditionWindows(1794665775).BearTimer("Burfurlur the Canny", 0) == new MainConditionTimer("00:23:20", true),
    "A clear/fair transition cut a continuous Bear window in two");
Check(ConditionForecast.BearWindow("Kirlirger the Abhorrent", 1687859641) is { Start: 1689823800, End: 1689825200 },
    "A confirmed rare fog beyond the subscription horizon vanished from the main list");
Check(ConditionForecast.BearWindow("Laideronnette", 1611100800) is { Start: 1611859600, End: 1611860600 },
    "A rare gap between consecutive rains exceeded the subscription horizon");
var referenceDigest = new System.Text.StringBuilder();
uint randomSeed = 0xd4335b99;
for (int sample = 0; sample < 64; sample++)
{
    randomSeed = unchecked(randomSeed * 1664525 + 1013904223);
    long at = 1451606400L + randomSeed % 694310400;
    var sampleRows = new MainConditionWindows(at);
    foreach (var (hunt, _, _) in bearRanges)
    {
        var timer = sampleRows.BearTimer(hunt, 0);
        var detail = sampleRows.Detail(hunt, 0);
        Check(detail.Phase == (timer.Active ? ConditionPhase.Active : ConditionPhase.Waiting)
            && detail.Timer.EndsWith(timer.Label, StringComparison.Ordinal), $"Row and detail disagree for {hunt} at {at}");
        referenceDigest.Append($"{hunt}|{at}|{(timer.Active ? 1 : 0)}|{timer.Label}\n");
    }
}
// Digest of the same 832 input/output rows produced offline by Bear main.95100519.
string digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(referenceDigest.ToString())));
Check(digest == "09FC86F0115AF91C69A235EECEBF6D9DE834F9CA54F2E956F937ABCC4EC9F6F6",
    $"Predictive timers differ from Bear's actual frontend across 64 dates: {digest}");
Console.WriteLine("PASS: 832 original Bear timer comparisons, 34 blank hunts, rare long waits, per-world gates and matching row/details.");

string subscriptionDirectory=Path.Combine(Path.GetTempPath(),"MagicBucket-subscriptions-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(subscriptionDirectory);
try
{
    var subscriptions=new ConditionSubscriptions(subscriptionDirectory);
    Check(ConditionCatalog.All.Count(x=>subscriptions.Contains(x.En))==13,"Compact default must retain the website's 13 timed subscriptions");
    string extra=ConditionCatalog.All.First(x=>!ConditionForecast.HasSpec(x.En)).En;
    subscriptions.Toggle(extra);
    Check(new ConditionSubscriptions(subscriptionDirectory).Contains(extra),"Subscription selection was not persisted");
    subscriptions.SelectAll(true);
    Check(ConditionCatalog.All.All(x=>new ConditionSubscriptions(subscriptionDirectory).Contains(x.En)),"All 47 S ranks must remain subscribable");
    subscriptions.SelectAll(false);
    Check(!ConditionCatalog.All.Any(x=>new ConditionSubscriptions(subscriptionDirectory).Contains(x.En)),"Cleared subscriptions returned after reload");
}
finally
{
    File.Delete(Path.Combine(subscriptionDirectory,"condition_subscriptions.json"));
    Directory.Delete(subscriptionDirectory);
}
Console.WriteLine("PASS: compact defaults, all-hunt selection and subscription persistence.");

foreach(string dc in new[]{"莫古力","猫小胖","陆行鸟"})
{
    Check(!BearRefreshPolicy.UsesMainSite(dc),"Other DC selected the main-site source");
    Check(!BearRefreshPolicy.CanStart(dc,false,TimeSpan.FromDays(100)),"Other DC started automatic loading");
    Check(BearRefreshPolicy.CanStart(dc,true,TimeSpan.FromSeconds(10)),"Explicit manual loading was refused");
    Check(!BearRefreshPolicy.CanStart(dc,true,TimeSpan.FromSeconds(9)),"Manual refresh throttle was lost");
}
Check(BearRefreshPolicy.UsesMainSite("豆豆柴")&&BearRefreshPolicy.CanStart("豆豆柴",false,TimeSpan.FromMinutes(15)),"Automatic main-site loading changed for 豆豆柴");
using(var history=JsonDocument.Parse("[{\"Time\":50},{\"Time\":200,\"Canceled\":true},{\"Time\":300,\"Canceled\":1},{\"Time\":100,\"Canceled\":0},{\"Time\":\"999\"}]"))
    Check(BearRefreshPolicy.LatestKill(history.RootElement)==100,"Canceled or invalid bear records changed the last kill");
using(var live=JsonDocument.Parse("[[1,100,true],[1,90,false]]"))
    Check(BearRefreshPolicy.MainSiteLatest(live.RootElement)==(100,true),"Main-site maintenance was mistaken for a canceled kill");
using(var live=JsonDocument.Parse("[[1,100,true],[1,200,false]]"))
    Check(BearRefreshPolicy.MainSiteLatest(live.RootElement)==(200,false),"A newer kill retained maintenance timing");
Check(BearRefreshPolicy.ResolveDeath(200,100,0,true)==100,"Manual bear loading must correct a canceled newer record");
Check(BearRefreshPolicy.ResolveDeath(200,100,250,true)==250,"Manual bear loading overwrote a newer Sonar kill");
Check(BearRefreshPolicy.ResolveDeath(200,0,0,true)==0,"Unknown authoritative history retained a stale kill");
Check(BearRefreshPolicy.ResolveDeath(200,100,0,false)==200,"Non-authoritative updates replaced a newer kill");
Check(BearRefreshPolicy.CompletionNotice("莫古力","公开熊站",350,376,0,false).StartsWith("刷新完成：莫古力"),"A completed manual refresh lost its notice");
Check(BearRefreshPolicy.CompletionNotice("猫小胖","公开熊站",0,329,0,false).StartsWith("刷新完成"),"An empty valid history must not be reported as network failure");
Check(BearRefreshPolicy.CompletionNotice("陆行鸟","公开熊站",20,24,3,false).Contains("刷新部分完成")&&BearRefreshPolicy.CompletionNotice("陆行鸟","公开熊站",20,24,3,false).Contains("3 次请求失败"),"A partial result was reported as complete");
Check(BearRefreshPolicy.CompletionNotice("莫古力","公开熊站",0,0,6,true).StartsWith("刷新失败"),"An unavailable service was reported as complete");
Check(BearRefreshPolicy.CompletionNotice("莫古力","公开熊站",12,16,0,true).Contains("超时或中止"),"An interrupted manual refresh lost its warning");
Console.WriteLine("PASS: three DCs require manual bear loading, main-site routing is restricted, and canceled records are ignored.");
Console.WriteLine("PASS: manual refresh notices distinguish complete, empty, partial, interrupted and failed results.");

void Check(bool condition, string message)
{
    checks++;
    if (!condition) throw new InvalidOperationException(message);
}
static Vector4 Unpack(uint rgba) => new((rgba >> 24) / 255f, ((rgba >> 16) & 255) / 255f, ((rgba >> 8) & 255) / 255f, (rgba & 255) / 255f);
static Vector4 Composite(Vector4 fg, Vector4 bg) => new(fg.X * fg.W + bg.X * (1 - fg.W), fg.Y * fg.W + bg.Y * (1 - fg.W), fg.Z * fg.W + bg.Z * (1 - fg.W), 1);
static double Contrast(Vector4 a, Vector4 b)
{
    double x = NativePalette.Luminance(a), y = NativePalette.Luminance(b);
    return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05);
}
internal sealed record ForecastReference(string En,double Now,double? Start,double? End);
