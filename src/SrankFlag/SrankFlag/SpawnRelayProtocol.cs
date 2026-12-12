using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SrankFlag;

internal readonly record struct RelayScope(uint WorldId, uint TerritoryId, uint InstanceId)
{
    internal bool Valid => WorldId is > 0 and <= ushort.MaxValue && TerritoryId is > 0 and <= ushort.MaxValue && InstanceId <= 9;
}

internal sealed record RelayTrackerSnapshot(uint WorldId, uint TerritoryId, uint InstanceId, long Time, IReadOnlyDictionary<uint, int> Data);

internal sealed class RelayTrackerData
{
    public uint WorldId { get; init; }
    public uint TerritoryId { get; init; }
    public uint InstanceId { get; init; }
    public long LastUpdateTime { get; init; }
    public Dictionary<uint, int> CounterData { get; init; } = [];
    [JsonIgnore] public RelayScope Scope => new(WorldId, TerritoryId, InstanceId);
}

internal sealed class RelayUserCounter
{
    public string UserName { get; init; } = "";
    public int TotalCount { get; init; }
    public Dictionary<uint, int>? Counter { get; init; }
}

internal sealed class RelayInbound
{
    public string Type { get; init; } = "";
    public uint WorldId { get; init; }
    public uint TerritoryId { get; init; }
    public uint InstanceId { get; init; }
    [JsonIgnore] public RelayScope Scope => new(WorldId, TerritoryId, InstanceId);
    public long Time { get; init; }
    public Dictionary<uint, int> Counter { get; init; } = [];
    public List<RelayTrackerData> TrackerData { get; init; } = [];
    public List<RelayUserCounter> UserCounter { get; init; } = [];
    public int Total { get; init; }
    public bool Failed { get; init; }
    public string? Leader { get; init; } = "";
    public bool HasResult { get; init; }
    public long ExpectMinTime { get; init; }
    public long ExpectMaxTime { get; init; }
    public float? StartPercent { get; init; }
    public float? Percent { get; init; }
    public string Message { get; init; } = "";
}

internal static class SpawnRelayProtocol
{
    internal const int MaxMessageBytes = 256 * 1024;
    internal const int IdleSeconds = 45 * 60;
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, MaxDepth = 12 };
    internal static bool SupportsAttempt(uint territory) => territory is
        147 or 400 or 402 or 612 or 613 or 621 or 813 or 814 or 817 or 957 or 959 or 961 or 1189 or 1191;

    internal static bool SupportsCounter(uint territory, uint subject, bool isItem) => (territory, isItem) switch
    {
        (147, false) => subject == 113,
        (402, false) => subject is 3540 or 3556 or 3580,
        (612, false) => subject is 5671 or 5685,
        (613, false) => subject is 5750 or 5751,
        (817, false) => subject is 8598 or 8599 or 8789,
        (957, false) => subject is 10697 or 10698 or 10701,
        (959, false) => subject is 10461 or 10462 or 10463,
        (400, true) => subject is 12536 or 12634,
        (621, true) => subject == 0,
        (813, true) => subject == 27850,
        (814, true) => subject == 27759,
        (961, true) => subject == 36256,
        (1189, true) => subject == 7767,
        (1191, true) => subject == 44091,
        _ => false
    };

    internal static string AddData(RelayScope scope, uint subject, bool isItem, long startTime)
    {
        if (!scope.Valid || !ValidTime(startTime) || !SupportsCounter(scope.TerritoryId, subject, isItem))
            throw new ArgumentException("无效的联网施工计数");
        return JsonSerializer.Serialize(new { Type = "AddData", scope.WorldId, scope.TerritoryId, scope.InstanceId,
            StartTime = startTime, Data = new Dictionary<uint, int> { [subject] = 1 }, IsItem = isItem });
    }

    internal static string Attempt(RelayScope scope, bool failed)
    {
        if (!scope.Valid || !SupportsAttempt(scope.TerritoryId)) throw new ArgumentException("该地图不支持联网施工结果");
        return JsonSerializer.Serialize(new { Type = "ggnore", scope.WorldId, scope.TerritoryId, scope.InstanceId, Failed = failed, Names = Array.Empty<string>() });
    }

    internal static string GetTrackerList(IReadOnlyList<string> worlds)
    {
        if (worlds.Count is 0 or > 64 || worlds.Any(name => string.IsNullOrWhiteSpace(name) || name.Length > 64 || name.Any(char.IsControl)))
            throw new ArgumentException("服务器列表无效");
        return JsonSerializer.Serialize(new { Type = "GetTrackerList", WorldId = 0, TerritoryId = 0, InstanceId = 0, ServerList = worlds.Distinct(StringComparer.Ordinal) });
    }

    internal static string NewConnection(RelayScope scope, IReadOnlyList<RelayTrackerSnapshot> trackers)
    {
        if (!scope.Valid || trackers.Count is 0 or > 128 || trackers.Any(row =>
            !new RelayScope(row.WorldId, row.TerritoryId, row.InstanceId).Valid || !ValidTime(row.Time) ||
            row.Data.Count is 0 or > 64 || row.Data.Any(pair => pair.Value <= 0 ||
            !(SupportsCounter(row.TerritoryId, pair.Key, false) || SupportsCounter(row.TerritoryId, pair.Key, true)))))
            throw new ArgumentException("施工计数快照无效");
        return JsonSerializer.Serialize(new { Type = "NewConnection", scope.WorldId, scope.TerritoryId, scope.InstanceId, Trackers = trackers });
    }

    private static bool ValidTime(long time) => time is > 0 and <= 253402300799;
    private static bool ValidCounts(Dictionary<uint, int>? counters) =>
        counters is { Count: <= 128 } && counters.Values.All(count => count >= 0);
    private static bool Has(JsonElement root, string field)
    {
        if (root.TryGetProperty(field, out _)) return true;
        foreach (var property in root.EnumerateObject())
            if (string.Equals(property.Name, field, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    internal static bool TryRead(ReadOnlyMemory<byte> json, out RelayInbound message)
    {
        message = null!;
        if (json.IsEmpty || json.Length > MaxMessageBytes) return false;
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 12 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.Deserialize<RelayInbound>(Options) is not { } result) return false;
            bool valid = result.Type switch
            {
                "Broadcast" or "Error" => !string.IsNullOrWhiteSpace(result.Message) && result.Message.Length <= 2048,
                "TrackerList" => Has(root, "TrackerData") && result.TrackerData is { Count: <= 2048 } &&
                    result.TrackerData.All(row => row != null && row.Scope.Valid && ValidTime(row.LastUpdateTime) && ValidCounts(row.CounterData)),
                "Counter" => result.Scope.Valid && ValidTime(result.Time) && ValidCounts(result.Counter) && result.Counter.Count != 0,
                "ChangeArea" => result.Scope.Valid && ValidTime(result.Time),
                "Attempt" => result.Scope.Valid && Has(root, "Failed") && (result.Time == 0 || ValidTime(result.Time)),
                "ggnore" => result.Scope.Valid && Has(root, "Failed") && result.Total >= 0 && ValidTime(result.Time) &&
                    ValidCounts(result.Counter) && result.UserCounter is { Count: <= 1024 } &&
                    result.UserCounter.All(user => user != null && user.UserName is { Length: <= 128 } &&
                        user.TotalCount >= 0 && (user.Counter == null || ValidCounts(user.Counter))) &&
                    (!result.HasResult || (ValidTime(result.ExpectMinTime) && ValidTime(result.ExpectMaxTime) && result.ExpectMaxTime > result.ExpectMinTime)),
                _ => false
            };
            if (!valid) return false;
            message = result;
            return true;
        }
        catch (JsonException) { return false; }
    }
}
