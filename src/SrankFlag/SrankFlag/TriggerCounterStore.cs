using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SrankFlag;

internal sealed class TriggerCounterStore
{
    private sealed record Archive(CounterScope Scope, DateTimeOffset Updated, Dictionary<string, int> Counts);
    internal static readonly TimeSpan Expiry = TimeSpan.FromMinutes(45);
    private readonly Dictionary<CounterScope, Archive> archives = [];
    private readonly string file;
    private readonly Func<DateTimeOffset> now;
    private readonly Action<string> warn;
    private DateTimeOffset nextSweep, nextSave;
    private bool dirty;
    internal TriggerCounterStore(string directory, Action<string> warn, Func<DateTimeOffset>? clock = null)
    {
        file = Path.Combine(directory, "trigger_counts.json");
        now = clock ?? (() => DateTimeOffset.UtcNow);
        this.warn = warn;
        try
        {
            if (!File.Exists(file)) return;
            var current = now();
            foreach (var row in JsonSerializer.Deserialize<Archive?[]>(File.ReadAllText(file)) ?? [])
            {
                if (row == null || !row.Scope.Valid || row.Counts == null || row.Updated > current || current - row.Updated >= Expiry)
                { dirty = true; continue; }
                var counts = row.Counts.Where(pair => pair.Value > 0 && CounterRules.ByKey.TryGetValue(pair.Key, out var rule)
                    && rule.Territory == row.Scope.Territory).ToDictionary(pair => pair.Key, pair => pair.Value);
                if (counts.Count != 0) archives[row.Scope] = row with { Counts = counts };
                if (counts.Count == 0 || counts.Count != row.Counts.Count) dirty = true;
            }
        }
        catch (Exception ex) { warn("无法读取本地触发计数：" + ex.Message); }
    }

    internal IReadOnlyList<CounterScope> Scopes => archives.Values.Where(row => now() - row.Updated < Expiry)
        .OrderByDescending(row => row.Updated).Select(row => row.Scope).ToArray();

    internal int Get(CounterScope scope, string key) =>
        archives.TryGetValue(scope, out var archive) && now() - archive.Updated < Expiry ? archive.Counts.GetValueOrDefault(key) : 0;

    internal bool Adjust(CounterScope scope, string key, int delta)
    {
        if (delta == 0 || !scope.Valid || !CounterRules.ByKey.TryGetValue(key, out var rule) || scope.Territory != rule.Territory) return false;
        var current = now();
        if (!archives.TryGetValue(scope, out var row) || current - row.Updated >= Expiry)
            row = new(scope, current, []);
        int previous = row.Counts.GetValueOrDefault(key);
        int next = (int)Math.Clamp((long)previous + delta, 0, int.MaxValue);
        if (previous == next) return false;
        if (next == 0) row.Counts.Remove(key); else row.Counts[key] = next;
        if (row.Counts.Count == 0) archives.Remove(scope);
        else archives[scope] = row with { Updated = current };
        MarkDirty(current);
        return true;
    }

    internal void Reset(CounterScope scope, string? huntEn = null)
    {
        if (!archives.TryGetValue(scope, out var row)) return;
        if (huntEn == null) archives.Remove(scope);
        else
        {
            foreach (var rule in CounterRules.All)
                if (rule.HuntEn == huntEn) row.Counts.Remove(rule.Key);
            if (row.Counts.Count == 0) archives.Remove(scope);
        }
        MarkDirty(now());
    }

    internal void Tick()
    {
        var current = now();
        if (current >= nextSweep)
        {
            nextSweep = current.AddMinutes(1);
            foreach (var row in archives.Values)
                if (current - row.Updated >= Expiry) { archives.Remove(row.Scope); MarkDirty(current); }
        }
        if (dirty && current >= nextSave) Flush();
    }

    private void MarkDirty(DateTimeOffset current)
    {
        if (!dirty) nextSave = current.AddSeconds(5);
        dirty = true;
    }

    internal void Flush()
    {
        if (!dirty) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(archives.Values));
            File.Move(file + ".tmp", file, overwrite: true);
            dirty = false;
        }
        catch (Exception ex)
        {
            nextSave = now().AddMinutes(1);
            warn("无法保存本地触发计数：" + ex.Message);
        }
    }
}
