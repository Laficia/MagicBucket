using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace SrankFlag;

internal enum SpawnPointKind { Candidate, Remaining, Excluded }

internal sealed record SpawnMapPoint(uint Territory, string World, uint Instance, string Map, int Id, float X, float Y,
    string Status, SpawnPointKind Kind = SpawnPointKind.Candidate);

internal sealed record PointMapObservation(double Observed, IReadOnlyDictionary<int, char> Flags, int Version, double Death, double Cutoff, bool Saved, bool Dormant = false)
{
    internal bool SameKnownRound(double now, double knownDeath) =>
        Observed > 0 && Observed <= now + 5 && Death > 0 && Cutoff > 0 && Death <= Observed + 5 &&
        Cutoff <= Observed + 5 && knownDeath <= Death + 1;
    internal bool Current(double now, double knownDeath, double verifiedAt = 0) => Saved && SameKnownRound(now, knownDeath) &&
        (now - Observed < 360 || Dormant && SpawnMapPoints.Fresh(verifiedAt, now, Observed, 600));
    internal bool Reviewable(double now, double knownDeath) => SameKnownRound(now, knownDeath) && now - Observed < 86400 && !Current(now, knownDeath);
    internal bool SupersededByNest(double anchor, double death) =>
        Math.Max(anchor, death) > Death + (death > 0 && Math.Abs(anchor - death) <= 1 ? 15 : 1);
}

internal static class SpawnMapPoints
{
    internal static bool MatchesCutoff(PointMapObservation row, double cutoff, long learnedAt) =>
        Math.Abs(row.Cutoff - cutoff) <= .001 || row.Observed > learnedAt + 1;

    internal static uint? SiteInstance(JsonElement row, string hunt)
    {
        if (!row.TryGetProperty("line", out var field) || field.ValueKind != JsonValueKind.Number || !field.TryGetUInt32(out var line) ||
            line is < 1 or > 9 || !row.TryGetProperty("huntName", out var name) || name.ValueKind != JsonValueKind.String) return null;
        return name.GetString() == hunt && line == 1 ? 0u : name.GetString() == $"{hunt} {line}" ? line : null;
    }

    internal static PointMapObservation? ParseObservation(JsonElement row, string world, string hunt, uint instance, int version, int[] pointIds, string dc)
    {
        static string? Text(JsonElement data, string key) => data.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
        static double Number(JsonElement data, string key) => data.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.Number &&
            field.TryGetDouble(out var number) && double.IsFinite(number) ? number : -1;
        if (row.ValueKind != JsonValueKind.Object || version < 0 || Number(row, "version") != version || pointIds.Length == 0 ||
            Text(row, "world") != world || Text(row, "hunt") != hunt || SiteInstance(row, hunt) != instance ||
            Text(row, "dc") != dc || Text(row, "source") != "tracker" ||
            Text(row, "cacheStatus") is not ("saved" or "stale") || !row.TryGetProperty("timer", out var timer) ||
            timer.ValueKind != JsonValueKind.Object || Number(timer, "line") != Math.Max(1u, instance) ||
            !row.TryGetProperty("points", out var points) || points.ValueKind != JsonValueKind.Object) return null;
        double stamp = Number(row, "observedAt"), death = Number(timer, "lastDeathTime"), mark = Number(timer, "lastMarkTime"), cutoff = Number(row, "cutoff");
        if (stamp <= 0 || stamp >= 253402300799 || death <= 0 || cutoff <= 0 || Math.Abs((mark > 0 ? mark : death) - cutoff) > .001) return null;
        var flags = new Dictionary<int, char>();
        foreach (var entry in points.EnumerateObject())
        {
            if (!int.TryParse(entry.Name, out var id) || !pointIds.Contains(id) || entry.Value.ValueKind != JsonValueKind.Object ||
                !entry.Value.TryGetProperty("state", out var state) || state.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return null;
            if (!state.GetBoolean()) continue;
            bool admin = entry.Value.TryGetProperty("admin", out var a) && a.ValueKind == JsonValueKind.True;
            bool verified = entry.Value.TryGetProperty("verified", out var v) && v.ValueKind == JsonValueKind.True;
            flags[id] = admin ? 'a' : verified ? 'r' : 'y';
        }
        bool dormant = row.TryGetProperty("dormant", out var saved) && saved.ValueKind == JsonValueKind.True;
        return new(stamp, flags, version, death, cutoff, Text(row, "cacheStatus") == "saved", dormant);
    }

    internal static double VerifiedAt(JsonElement snapshot, double now)
    {
        if (snapshot.ValueKind != JsonValueKind.Object || !snapshot.TryGetProperty("source", out var source) ||
            source.ValueKind != JsonValueKind.String || source.GetString() != "tracker" ||
            !snapshot.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.Object ||
            !status.TryGetProperty("error", out var error) || (error.ValueKind != JsonValueKind.Null &&
                (error.ValueKind != JsonValueKind.String || !string.IsNullOrEmpty(error.GetString()))) ||
            !snapshot.TryGetProperty("updatedAt", out var updated) || updated.ValueKind != JsonValueKind.Number ||
            !updated.TryGetDouble(out double stamp) || !Fresh(stamp, now, 0, 600)) return 0;
        return stamp;
    }

    internal readonly record struct Round(double Death, double Cutoff)
    {
        internal bool Matches(PointMapObservation row) =>
            Math.Abs(Death - row.Death) <= .001 && Math.Abs(Cutoff - row.Cutoff) <= .001;

        // A scoped response can arrive before the next bulk snapshot for a new cycle.
        internal bool SupersededBy(PointMapObservation row, double updatedAt) =>
            row.Observed > updatedAt && row.Death >= Death && (row.Death > Death || row.Cutoff > Cutoff);
    }

    internal static Round? ReadRound(JsonElement timers, string world, string dc, string hunt, uint siteLine, double now)
    {
        static bool Object(JsonElement obj, string key, out JsonElement result)
        {
            result = default;
            return obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out result) && result.ValueKind == JsonValueKind.Object;
        }
        static bool Recent(JsonElement obj, string key, double now) =>
            obj.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.Number &&
            field.TryGetDouble(out var stamp) && Fresh(stamp, now, 0, 600);
        static string? Text(JsonElement obj, string key) =>
            obj.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;
        if (!Object(timers, dc, out var area) || Text(area, "dc") != dc || Text(area, "source") != "tracker" ||
            !Recent(area, "generated", now) || !Object(area, "trackerStatus", out var status) ||
            Text(status, "state") is not ("ok" or "partial") || !Recent(status, "lastSuccessAt", now) ||
            !Object(area, "live", out var live) || !Object(live, world, out var hunts) ||
            !hunts.TryGetProperty(hunt, out var rows) || rows.ValueKind != JsonValueKind.Array) return null;
        double death = 0;
        foreach (var row in rows.EnumerateArray())
            if (row.ValueKind == JsonValueKind.Array && row.GetArrayLength() >= 2 && row[0].ValueKind == JsonValueKind.Number &&
                row[0].TryGetUInt32(out var line) && line == siteLine && row[1].ValueKind == JsonValueKind.Number && row[1].TryGetDouble(out death)) break;
        if (death <= 0 || death > now + 5 || !Object(area, "trackerMeta", out var meta) || !Object(meta, world, out var maps) ||
            !maps.TryGetProperty(hunt, out var details) || details.ValueKind != JsonValueKind.Array) return null;
        foreach (var row in details.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("line", out var number) || number.ValueKind != JsonValueKind.Number ||
                !number.TryGetUInt32(out var line) || line != siteLine) continue;
            if (!row.TryGetProperty("lastMarkTime", out var mark) || mark.ValueKind == JsonValueKind.Null) return new(death, death);
            if (mark.ValueKind != JsonValueKind.Number || !mark.TryGetDouble(out var cutoff) || cutoff < 0 || cutoff > now + 5) return null;
            return new(death, cutoff > 0 ? cutoff : death);
        }
        return null;
    }

    internal static bool Fresh(double stamp, double now, double latestDeath, int maxAge) =>
        stamp > 0 && stamp >= latestDeath && stamp <= now + 5 && now - stamp < maxAge;

    // The site's green map matches Nest coordinates to the nearest non-B tracker point.
    // IDs belong to separate catalogues. An exclusion from either source wins.
    internal static IReadOnlyList<SpawnMapPoint> MergeNest(IReadOnlyList<SpawnMapPoint> tracker, IReadOnlyList<SpawnMapPoint> nest)
    {
        if (tracker.Count == 0) return nest;
        if (nest.Count == 0) return tracker;
        var scope = tracker[0];
        if (nest.Any(p => p.World != scope.World || p.Territory != scope.Territory || p.Instance != scope.Instance || p.Map != scope.Map))
            return tracker;

        var result = tracker.ToArray();
        bool nestOnly = scope.Kind == SpawnPointKind.Candidate;
        int matched = 0;
        foreach (var point in nest)
        {
            int best = -1;
            double distance = .55 * .55;
            for (int index = 0; index < tracker.Count; index++)
            {
                double x = (double)point.X - tracker[index].X;
                double y = (double)point.Y - tracker[index].Y;
                double squared = x * x + y * y;
                if (squared < distance) { best = index; distance = squared; }
            }
            if (best < 0) continue;
            var target = result[best];
            if (target.Kind == SpawnPointKind.Candidate) matched++;
            if (target.Kind != SpawnPointKind.Excluded && (point.Kind == SpawnPointKind.Excluded || nestOnly))
                result[best] = target with { Status = point.Status, Kind = point.Kind };
        }
        // Without a tracker observation, a changed catalogue must not invent green points.
        return nestOnly && (matched != tracker.Count || matched != nest.Count) ? nest : result;
    }

    internal static IReadOnlyList<SpawnMapPoint> BuildStatic(SpawnLocation location, string en, string map, int[] ids,
        float[][] coordinates, int[] bRanks)
    {
        (int Id, float X, float Y) shared = (location.Territory, en) switch
        {
            (138, "Bonnacon") => (17, 19.60f, 19.55f),
            (398, "Senmurv") => (20, 27.40f, 37.25f),
            (816, "Aglaope") => (17, 29.25f, 5.45f),
            _ => default
        };
        int index = shared.Id == 0 ? -1 : Array.IndexOf(ids, shared.Id);
        if (!bRanks.Contains(shared.Id) || index < 0 || index >= coordinates.Length ||
            coordinates[index] is not [var x, var y, ..] ||
            MathF.Pow(x - shared.X, 2) + MathF.Pow(y - shared.Y, 2) > 0.15f * 0.15f)
            return Build(location, map, ids, coordinates, bRanks, null);
        return Build(location, map, ids, coordinates, bRanks.Where(id => id != shared.Id).ToArray(), null)
            .Select(point => point.Id == shared.Id ? point with { Status = "候选点 · B/S 共用" } : point).ToArray();
    }

    internal static IReadOnlyList<SpawnMapPoint> Build(SpawnLocation location, string map, int[] ids, float[][] positions,
        int[] bRanks, IReadOnlyDictionary<int, char>? currentLine)
    {
        if (ids.Length != positions.Length) return [];
        var result = new List<SpawnMapPoint>(ids.Length);
        for (int index = 0; index < ids.Length; index++)
        {
            int id = ids[index];
            var coordinates = positions[index];
            if (bRanks.Contains(id) || coordinates is not [var x, var y, ..] || !float.IsFinite(x) ||
                !float.IsFinite(y) || x <= 0 || y <= 0) continue;
            (string status, SpawnPointKind kind) = currentLine == null ? ("候选点", SpawnPointKind.Candidate) : currentLine.GetValueOrDefault(id) switch
            {
                'a' => ("管理员排除", SpawnPointKind.Excluded),
                'r' => ("熊站排除", SpawnPointKind.Excluded),
                'y' => ("玩家排除", SpawnPointKind.Excluded),
                _ => ("可踩", SpawnPointKind.Remaining)
            };
            result.Add(new(location.Territory, location.World, location.Instance, map, id, x, y, status, kind));
        }
        return result;
    }
}
