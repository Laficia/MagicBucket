using System;
using System.Collections.Generic;
using System.Text.Json;

namespace SrankFlag;

// A failed read is different from a current board with no hunts.
internal sealed record HuntBoard(long ObservedAt, double GeneratedAt, int WorldCount, IReadOnlyList<HuntBoard.Entry> Entries)
{
    internal readonly record struct Entry(string Hunt, string World, double SpawnedAt)
    {
        internal bool Expired(long now) => now - SpawnedAt > 20 * 3600;
        internal bool Killed(double death) => death >= SpawnedAt - 30;
    }

    // The server rewrites the file only on a new event. A successful re-fetch of
    // an unchanged file confirms connectivity without changing any spawn time.
    internal bool Current(long now) => ObservedAt > 0 && now - ObservedAt <= 20 * 60 && ObservedAt <= now + 60;

    internal static HuntBoard? Parse(JsonElement root, Func<string, bool> includesWorld, long now)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("relay", out var worlds) ||
            worlds.ValueKind != JsonValueKind.Object) return null;
        double generated = 0;
        if (root.TryGetProperty("generated", out var timestamp) &&
            (timestamp.ValueKind != JsonValueKind.Number || !timestamp.TryGetDouble(out generated) ||
             !double.IsFinite(generated) || generated < 0 || generated > now + 60))
            return null;

        var entries = new List<Entry>();
        int count = 0;
        bool hasWorlds = false;
        foreach (var world in worlds.EnumerateObject())
        {
            hasWorlds = true;
            if (!includesWorld(world.Name)) continue;
            if (world.Value.ValueKind != JsonValueKind.Object) return null;
            count++;
            foreach (var hunt in world.Value.EnumerateObject())
            {
                var values = hunt.Value;
                if (values.ValueKind != JsonValueKind.Array || values.GetArrayLength() < 3 ||
                    values[0].ValueKind != JsonValueKind.Number || !values[0].TryGetDouble(out var spawn) ||
                    !double.IsFinite(spawn) || spawn > now + 60) return null;
                if (spawn > 0) entries.Add(new(hunt.Name, world.Name, spawn));
            }
        }
        if (hasWorlds && count == 0) return null;
        return new HuntBoard(now, generated, count, entries);
    }
}
