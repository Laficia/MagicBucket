using System;
using System.Collections.Generic;
using System.Linq;

namespace SrankFlag;

// Counter supplies the round start; TrackerList only supplies its last activity.
// Keep the same object for one round so a pending confirmation cannot cross rounds.
internal sealed class SpawnRelayRound
{
    internal static readonly IReadOnlyDictionary<(uint Territory, uint Subject), string> Labels =
        CounterRules.All.Where(rule => rule.Kind != CounterEventKind.Manual)
            .ToDictionary(rule => (rule.Territory, rule.Subject), rule => rule.Label);

    internal readonly Dictionary<uint, int> Counts = [];
    internal long Seen { get; private set; }
    private long start;

    internal static SpawnRelayRound? Merge(SpawnRelayRound? previous, uint territory,
        IReadOnlyDictionary<uint, int> data, long start, long seen)
    {
        if (!SpawnRelayProtocol.SupportsAttempt(territory)) return previous;
        var round = previous;
        if (previous != null)
        {
            long boundary = previous.start == 0 ? previous.Seen : previous.start;
            if (start == 0 ? seen < boundary : start < previous.start) return previous;
            if (start > boundary) round = null;
        }
        foreach (var (subject, value) in data)
        {
            if (value < 0 || !Labels.ContainsKey((territory, subject))) continue;
            round ??= new();
            round.Counts[subject] = Math.Max(round.Counts.GetValueOrDefault(subject), value);
            if (start > 0) round.start = start;
            round.Seen = Math.Max(seen, round.Seen);
        }
        return round ?? previous;
    }
}
