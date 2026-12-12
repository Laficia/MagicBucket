using SrankFlag;

int checks = 0;
const string World = "白金幻象";
const uint Destination = 1191;
TeleportArrivalState Read(TeleportArrivalGate gate, double seconds, uint territory = Destination,
    string world = World, bool zoning = false, bool ready = true)
    => gate.Observe(world, territory, zoning, ready, TimeSpan.FromSeconds(seconds));
void Check(bool ok, string name)
{
    checks++;
    if (!ok) throw new Exception(name);
}

// Screenshot regression: cross-world succeeds, map teleport never happens.
// Timeout must never grant permission to craft or run a trigger.
var stalled = new TeleportArrivalGate(World, Destination, false);
int preparationCalls = 0;
for (int seconds = 0; seconds <= 125; seconds++)
    if (Read(stalled, seconds, territory: 960) == TeleportArrivalState.Arrived) preparationCalls++;
Check(preparationCalls == 0, "A failed teleport continued into preparation");
Check(Read(stalled, 126) == TeleportArrivalState.TimedOut, "A timed-out request revived after later map arrival");

var wrongWorld = new TeleportArrivalGate(World, Destination, false);
Check(Read(wrongWorld, 0, world: "神意之地") == TeleportArrivalState.Waiting, "Wrong world accepted");
Check(Read(wrongWorld, 10, world: "神意之地") == TeleportArrivalState.Waiting, "Matching map in another world accepted");
Check(Read(wrongWorld, 11) == TeleportArrivalState.Waiting, "Arrival was not stabilized");
Check(Read(wrongWorld, 11.5) == TeleportArrivalState.Arrived, "Valid cross-world arrival refused");

var transition = new TeleportArrivalGate(World, Destination, false);
Check(Read(transition, 0, zoning: true, ready: false) == TeleportArrivalState.Waiting, "Loading accepted as arrival");
Check(Read(transition, 1, ready: false) == TeleportArrivalState.Waiting, "Missing/unready player accepted");
Check(Read(transition, 2) == TeleportArrivalState.Waiting, "First loaded snapshot accepted");
Check(Read(transition, 2.25, zoning: true) == TeleportArrivalState.Waiting, "A second loading phase was ignored");
Check(Read(transition, 3) == TeleportArrivalState.Waiting, "Stability survived a loading phase");
Check(Read(transition, 3.5) == TeleportArrivalState.Arrived, "Stable landed player refused");

var sameZone = new TeleportArrivalGate(World, Destination, true);
Check(Read(sameZone, 0) == TeleportArrivalState.Waiting, "Same-zone request immediately counted as arrival");
Check(Read(sameZone, 4, ready: false) == TeleportArrivalState.Waiting, "A cast counted as zoning");
Check(Read(sameZone, 8) == TeleportArrivalState.Waiting, "Canceled cast counted as arrival");
Check(Read(sameZone, 89) == TeleportArrivalState.Waiting, "Same-zone timeout continued without a zone transition");
Check(Read(sameZone, 90) == TeleportArrivalState.TimedOut, "Same-zone failure did not stop");
var sameZoneSuccess = new TeleportArrivalGate(World, Destination, true);
Read(sameZoneSuccess, 3, zoning: true, ready: false);
Check(Read(sameZoneSuccess, 6) == TeleportArrivalState.Waiting, "Same-zone arrival was not stabilized");
Check(Read(sameZoneSuccess, 6.5) == TeleportArrivalState.Arrived, "Actual same-zone teleport failed");

var invalid = new TeleportArrivalGate(World, 0, false);
Check(Read(invalid, 1, territory: 0) == TeleportArrivalState.Waiting, "Unknown territory counted as arrival");
Console.WriteLine($"PASS: {checks} travel regressions (stalled, wrong world/map, loading, canceled cast, same-zone arrival, timeout).");
bool Leaves(uint territory = 1045, uint duty = 56, uint job = 36, int members = 0, bool unrestricted = true,
    bool bound = true, bool zoning = false) => AutoLeaveRule.Allows(territory, duty, job, members, unrestricted, bound, zoning);
Check(Leaves(), "Solo unrestricted BLU in normal Ifrit should leave");
Check(!Leaves(territory: 292) && !Leaves(duty: 0), "Wrong territory or duty");
Check(!Leaves(job: 35) && !Leaves(job: 0), "Unknown and non-BLU jobs");
Check(!Leaves(members: 1) && !Leaves(members: -1), "Grouped or unknown party");
Check(!Leaves(unrestricted: false), "Unrestricted entry flag missing");
Check(!Leaves(bound: false) && !Leaves(zoning: true), "Outside or transitioning duty");
Console.WriteLine("PASS: 6 automatic duty-exit checks.");

int beforeForecaster = checks;
Check(!ForecasterArrival.CanDismount(30f, true, 0f), "Forecaster started dismounting 30 yalms before the flag");
Check(!ForecasterArrival.CanDismount(25f, false, null), "A stalled route farther away counted as arrival");
Check(!ForecasterArrival.CanDismount(0f, true, 20f), "Flying above the correct X/Z counted as landing");
Check(!ForecasterArrival.CanDismount(2f, true, null), "Missing terrain height interrupted the descent");
Check(!ForecasterArrival.CanDismount(4f, true, -12f), "A point on a higher floor counted as reachable");
Check(ForecasterArrival.CanDismount(5f, true, 2f) && ForecasterArrival.CanDismount(5f, true, -2f),
    "Landing exactly at either height boundary was refused");
Check(!ForecasterArrival.CanDismount(5.001f, true, 0f) && !ForecasterArrival.CanDismount(2f, true, 2.001f),
    "A coordinate beyond the landing tolerance passed");
Check(ForecasterArrival.CanDismount(4f, false, null), "A mounted player already on the ground still required terrain height");
Check(!ForecasterArrival.CanDismount(-1f, false, null), "Negative distance counted as valid");
foreach (var invalidDistance in new[] { float.NaN, float.NegativeInfinity, float.PositiveInfinity })
{
    Check(!ForecasterArrival.CanDismount(invalidDistance, false, null), "Non-finite navigation distance passed");
    Check(!ForecasterArrival.CanDismount(0f, true, invalidDistance), "Non-finite ground height passed in flight");
}
Console.WriteLine($"PASS: {checks - beforeForecaster} Forecaster dismount checks.");

int beforeSchedule = checks;
var ticks = new Queue<Action>();
bool atDestination = true;
int calls = 0, errors = 0, timeouts = 0;
var schedule = new TravelSchedule((action, _) => ticks.Enqueue(action), () => atDestination, _ => errors++);
schedule.Schedule(() => calls++, TimeSpan.Zero);
schedule.Stop();
schedule.Schedule(() => calls++, TimeSpan.Zero);
schedule.Resume();
ticks.Dequeue()();
Check(calls == 0 && ticks.Count == 0, "Stopped trip resumed old callbacks");
schedule.Schedule(() => calls++, TimeSpan.Zero);
atDestination = false;
ticks.Dequeue()();
Check(calls == 0, "Location guard checked too early");
atDestination = true;

int attempts = 0;
schedule.WaitUntil(() => ++attempts == 1 ? throw new Exception("loading") : true,
    () => calls++, () => timeouts++, 2, 250);
ticks.Dequeue()();
ticks.Dequeue()();
Check(attempts == 2 && calls == 1 && errors == 0 && timeouts == 0, "Transient state read prevented recovery");
schedule.WaitUntil(() => true, () => { calls++; throw new Exception("after command"); },
    () => timeouts++, 2, 250);
ticks.Dequeue()();
Check(calls == 2 && errors == 1 && timeouts == 0 && ticks.Count == 0, "Exception after action caused duplicate dispatch");
schedule.WaitUntil(() => false, () => calls++, () => timeouts++, 1, 250);
ticks.Dequeue()();
ticks.Dequeue()();
Check(calls == 2 && timeouts == 1 && ticks.Count == 0, "Exhausted wait did not time out exactly once");
schedule.WaitUntil(() => { schedule.Stop(); schedule.Resume(); return false; }, () => calls++, () => timeouts++, 2, 250);
ticks.Dequeue()();
Check(calls == 2 && timeouts == 1 && ticks.Count == 0, "A stale retry leaked into a new trip");
Check(TravelSchedule.AdvanceWait(100, 62, TimeSpan.FromSeconds(39.9)) == (61, false), "Minute retry fired early");
Check(TravelSchedule.AdvanceWait(100, 61, TimeSpan.FromSeconds(43)) == (57, true), "Delayed frames skipped the minute retry");
Check(TravelSchedule.AdvanceWait(100, 57, TimeSpan.FromSeconds(44)) == (56, false), "Minute retry repeated");
Check(TravelSchedule.AdvanceWait(100, 61, TimeSpan.FromSeconds(120)) == (0, false), "Expired wait scheduled a late retry");
Console.WriteLine($"PASS: {checks - beforeSchedule} travel scheduling checks.");
