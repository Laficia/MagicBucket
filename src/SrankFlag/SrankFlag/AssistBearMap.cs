using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SrankFlag;

internal sealed class AssistBearMap
{
    private DateTimeOffset nextRequest;
    private readonly Dictionary<SpawnLocation, DateTimeOffset> checkedSite = [];
    internal SpawnLocation? Pending { get; private set; }

    internal bool Begin(SpawnLocation key, DateTimeOffset now, out string reason)
    {
        if (Pending.HasValue) reason = "已有排点查询进行中。";
        else if (checkedSite.TryGetValue(key, out var checkedAt) && now - checkedAt < TimeSpan.FromMinutes(2))
            reason = "该地点两分钟内已获取排点，请查看当前结果。";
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

    internal void End(SpawnLocation key, DateTimeOffset now, TimeSpan retryAfter)
    {
        if (Pending != key) return;
        Pending = null;
        if (retryAfter > TimeSpan.Zero && now + retryAfter > nextRequest) nextRequest = now + retryAfter;
    }

    internal void MarkSiteQuery(SpawnLocation key, DateTimeOffset now) => checkedSite[key] = now;

    internal static async Task<(PointMapObservation? Row, TimeSpan Retry, string Notice, double Cutoff, bool Pending)> FetchSite(
        HttpClient client, SpawnLocation key, string hunt, int version, int[] ids, CancellationToken token, string dc)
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
}
