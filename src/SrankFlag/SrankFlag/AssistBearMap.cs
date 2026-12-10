using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SrankFlag;

internal sealed class AssistBearMap
{
    internal static readonly Uri Endpoint = new("https://tracker-api.beartoolkit.com/public/huntmap");
    internal sealed record Snapshot(DateTimeOffset At, IReadOnlyList<SpawnMapPoint> Points);
    private readonly Dictionary<SpawnLocation, Snapshot> cache = new();
    private DateTimeOffset nextRequest;
    private readonly Dictionary<SpawnLocation, DateTimeOffset> checkedSite = [];
    internal SpawnLocation? Pending { get; private set; }
    internal Snapshot? Find(SpawnLocation key) => cache.GetValueOrDefault(key);
    internal IEnumerable<uint> KnownLines(string world, uint territory, DateTimeOffset now) => cache
        .Where(pair => pair.Key.World == world && pair.Key.Territory == territory && now - pair.Value.At < TimeSpan.FromMinutes(2))
        .Select(pair => pair.Key.Instance);

    internal bool Begin(SpawnLocation key, DateTimeOffset now, out string reason)
    {
        if (Pending.HasValue) reason = "已有排点查询进行中。";
        else if ((Find(key) is { } cached && now - cached.At < TimeSpan.FromMinutes(2)) ||
            (checkedSite.TryGetValue(key, out var checkedAt) && now - checkedAt < TimeSpan.FromMinutes(2))) reason = "该地点两分钟内已获取排点，请查看当前结果。";
        else if (now < nextRequest) reason = $"请在 {Math.Ceiling((nextRequest - now).TotalSeconds)} 秒后再获取排点。";
        else
        {
            Pending = key;
            nextRequest = now.AddSeconds(15);
            reason = "";
            return true;
        }
        return false;
    }

    internal void End(SpawnLocation key, SpawnLocation? current, DateTimeOffset now, IReadOnlyList<SpawnMapPoint>? points, TimeSpan retryAfter)
    {
        if (Pending != key) return;
        Pending = null;
        if (retryAfter > TimeSpan.Zero && now + retryAfter > nextRequest) nextRequest = now + retryAfter;
        if (current == key && points != null) cache[key] = new(now, points);
    }

    internal void MarkSiteQuery(SpawnLocation key, DateTimeOffset now) => checkedSite[key] = now;

    internal static async Task<(PointMapObservation? Row, TimeSpan Retry, string Notice, double Cutoff, bool Pending)> FetchSite(
        HttpClient client, SpawnLocation key, string hunt, int version, int[] ids, CancellationToken token, string dc = "豆豆柴")
    {
        uint siteLine = Math.Max(1u, key.Instance);
        string url = $"https://119.29.119.179/api/tracker-points?dc={Uri.EscapeDataString(dc)}&world={Uri.EscapeDataString(key.World)}&hunt={Uri.EscapeDataString(hunt)}&line={siteLine}";
        using var response = await client.GetAsync(url, token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.TooManyRequests || response.Headers.RetryAfter != null)
        {
            var retry = response.Headers.RetryAfter;
            var delay = retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromMinutes(1);
            return (null, TimeSpan.FromSeconds(Math.Max(15, delay.TotalSeconds)), "主站限流，稍后重试", 0, false);
        }
        if (!response.IsSuccessStatusCode) return (null, TimeSpan.Zero, "熊站排点暂不可用", 0, false);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
        var root = doc.RootElement;
        bool HasText(string field, string expected) => root.TryGetProperty(field, out var part) &&
            part.ValueKind == JsonValueKind.String && part.GetString() == expected;
        if (root.ValueKind != JsonValueKind.Object || !HasText("source", "tracker") || !HasText("dc", dc) ||
            !HasText("world", key.World) || !HasText("hunt", hunt) || !root.TryGetProperty("line", out var line) ||
            line.ValueKind != JsonValueKind.Number || !line.TryGetUInt32(out uint actualLine) || siteLine != actualLine)
            return (null, TimeSpan.Zero, "排点数据范围不符", 0, false);
        if (root.TryGetProperty("unreported", out var unreported) && unreported.ValueKind == JsonValueKind.True)
            return (null, TimeSpan.Zero, "熊站暂无本服本线排点", 0, false);
        if (root.TryGetProperty("pending", out var pending) && pending.ValueKind == JsonValueKind.True)
        {
            double cutoff = root.TryGetProperty("cutoff", out var value) && value.ValueKind == JsonValueKind.Number &&
                value.TryGetDouble(out var stamp) && double.IsFinite(stamp) && stamp > 0 ? stamp : 0;
            return (null, TimeSpan.Zero, "熊站本轮排点正在同步", cutoff, true);
        }
        var observation = SpawnMapPoints.ParseObservation(root, key.World, hunt, key.Instance, version, ids, dc);
        return (observation, TimeSpan.Zero, observation == null ? "排点版本或轮次不符" : "已读取熊站排点",
            observation?.Cutoff ?? 0, false);
    }

    internal static async Task<(IReadOnlyList<SpawnMapPoint>? Points, TimeSpan RetryAfter)> Fetch(
        HttpClient client, SpawnLocation key, string map, string hunt, CancellationToken token)
    {
        string huntKey = key.Instance == 0 ? hunt : hunt + " " + key.Instance.ToString(CultureInfo.InvariantCulture);
        using var data = new StringContent(JsonSerializer.Serialize(new { HuntName = huntKey, WorldName = key.World }), Encoding.UTF8, "application/json");
        using var response = await client.PostAsync(Endpoint, data, token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.TooManyRequests || response.StatusCode == HttpStatusCode.ServiceUnavailable)
        {
            var retry = response.Headers.RetryAfter;
            var cooldown = retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromMinutes(1);
            return (null, TimeSpan.FromSeconds(Math.Max(15, cooldown.TotalSeconds)));
        }
        response.EnsureSuccessStatusCode();
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
        if (json.RootElement.ValueKind != JsonValueKind.Object || !json.RootElement.TryGetProperty("spawnPoints", out var rows) ||
            rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > 256) throw new InvalidDataException("排点响应格式无效");
        var result = new List<SpawnMapPoint>();
        var seen = new HashSet<int>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("key", out var field) ||
                field.ValueKind != JsonValueKind.String || field.GetString() is not { } pointKey ||
                !pointKey.StartsWith("SpawnPoint", StringComparison.Ordinal) ||
                !int.TryParse(pointKey.AsSpan("SpawnPoint".Length), NumberStyles.None, CultureInfo.InvariantCulture, out int id) ||
                !Coordinate(row, "x", out float x) || !Coordinate(row, "y", out float y) || !seen.Add(id))
                throw new InvalidDataException("排点编号或坐标无效");
            result.Add(new(key.Territory, key.World, key.Instance, map, id, x, y, "熊站候选", SpawnPointKind.Remaining));
        }
        return (result, TimeSpan.Zero);
    }

    private static bool Coordinate(JsonElement row, string name, out float coordinate)
    {
        coordinate = 0;
        return row.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.Number &&
            field.TryGetSingle(out coordinate) && float.IsFinite(coordinate) && coordinate is > 0 and <= 100;
    }
}
