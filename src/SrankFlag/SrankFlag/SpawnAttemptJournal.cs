using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SrankFlag;

internal readonly record struct SpawnLocation(string World, uint Territory, uint Instance);
internal sealed record SpawnAttemptRecord(DateTimeOffset At, string World, uint Territory, uint Instance, string Map, string Hunt, bool Success);

internal sealed class SpawnAttemptJournal
{
    private const int Capacity = 1000;
    private readonly string file;
    private SpawnAttemptRecord[] entries = [];
    private bool readable = true;

    internal SpawnAttemptJournal(string directory, Action<string>? warn = null)
    {
        file = Path.Combine(directory, "spawn_attempts.json");
        try
        {
            if (File.Exists(file))
            {
                var loaded = JsonSerializer.Deserialize<SpawnAttemptRecord[]>(File.ReadAllText(file));
                if (loaded == null || loaded.Any(entry => !Valid(entry))) throw new InvalidDataException("记录格式无效");
                entries = loaded.Take(Capacity).ToArray();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            readable = false;
            warn?.Invoke("尝试历史读取失败，保留原文件：" + ex.Message);
        }
    }

    private static bool Valid(SpawnAttemptRecord? entry) => entry is { Territory: > 0 } && entry.At != default &&
        !string.IsNullOrWhiteSpace(entry.World) && !string.IsNullOrWhiteSpace(entry.Map) && !string.IsNullOrWhiteSpace(entry.Hunt);

    internal void Add(SpawnAttemptRecord entry)
    {
        if (!Valid(entry)) throw new ArgumentException("尝试地点或怪名不完整");
        if (!readable) throw new InvalidDataException("已有历史无法读取，未覆盖原文件");
        var updated = entries.Prepend(entry with { At = entry.At.ToUniversalTime() }).Take(Capacity).ToArray();
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string pending = file + ".tmp";
        File.WriteAllText(pending, JsonSerializer.Serialize(updated));
        File.Move(pending, file, true);
        entries = updated;
    }

    internal IReadOnlyList<SpawnAttemptRecord> Query(SpawnLocation? location = null, int limit = 20) => entries
        .Where(entry => location is not { } key ||
            (entry.World == key.World && entry.Territory == key.Territory && entry.Instance == key.Instance))
        .Take(Math.Clamp(limit, 0, Capacity)).ToArray();
}
