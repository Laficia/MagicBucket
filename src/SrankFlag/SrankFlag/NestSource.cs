using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SrankFlag;

internal static class NestSource
{
    private const string Root = "https://119.29.119.179/srank/data/nest-source/nest-";
    private static readonly HttpClient Client = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(6), MaxResponseContentBufferSize = 262144 };

    internal sealed record Map(double Observed, double Anchor, double Death, IReadOnlyList<SpawnMapPoint> Points)
    {
        private double RoundLimit => Math.Max(Anchor, Death) + (Death > 0 && Math.Abs(Anchor - Death) <= 1 ? 15 : 1);

        internal bool Current(double now, double latestDeath) => Anchor > 0 && latestDeath <= RoundLimit &&
            SpawnMapPoints.Fresh(Observed, now, latestDeath, 720);
    }

    internal sealed record Timer(double Observed, double Anchor, double Death, double OpensAt, double EndsAt, bool Maintenance)
    {
        internal bool Current(double now) => SpawnMapPoints.Fresh(Observed, now, 0, 1200);
        internal bool HasNewerRecord(double timestamp) => timestamp > Anchor + (Maintenance ? 1 : 15);
    }

    internal static async Task<JsonDocument> Fetch(string dc, CancellationToken token)
    {
        using var response = await Client.GetAsync(Root + Uri.EscapeDataString(dc) + ".json", token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
    }

    private static double Number(JsonElement obj, string name) => obj.ValueKind == JsonValueKind.Object &&
        obj.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetDouble(out var number) && double.IsFinite(number) ? number : 0;

    private static string? Text(JsonElement obj, string key) => obj.ValueKind == JsonValueKind.Object &&
        obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Object(JsonElement parent, string key, out JsonElement value)
    {
        value = default;
        return parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(key, out value) && value.ValueKind == JsonValueKind.Object;
    }

    internal static bool Current(JsonElement root, string dc, double now, out double observed)
    {
        observed = Number(root, "observedAt");
        return Text(root, "source") == "nest" && Text(root, "dc") == dc && SpawnMapPoints.Fresh(observed, now, 0, 720);
    }

    internal static uint[] Lines(JsonElement root, string dc, SpawnLocation key, string hunt, double now)
    {
        if (!Current(root, dc, now, out _) || !Object(root, "maps", out var maps) || !Object(maps, hunt, out var info) ||
            Number(info, "territory") != key.Territory || !Object(root, "worlds", out var worlds) ||
            !Object(worlds, key.World, out var world) || !Object(world, hunt, out var named)) return [];
        return named.EnumerateObject()
            .Select(entry => uint.TryParse(entry.Name, NumberStyles.None, CultureInfo.InvariantCulture, out uint line) && line <= 9 ? (uint?)line : null)
            .Where(line => line.HasValue).Select(line => line.GetValueOrDefault()).Order().ToArray();
    }

    internal static Map? ParseMap(JsonElement root, string dc, SpawnLocation key, string hunt, string map, double latestDeath, double now)
    {
        if (!Current(root, dc, now, out var observed) || !Object(root, "maps", out var maps) || !Object(maps, hunt, out var info) ||
            Number(info, "territory") != key.Territory || !info.TryGetProperty("points", out var points) ||
            points.ValueKind != JsonValueKind.Array || points.GetArrayLength() is < 1 or > 256 ||
            !Object(root, "worlds", out var worlds) || !Object(worlds, key.World, out var world) || !Object(world, hunt, out var named) ||
            !Object(named, key.Instance.ToString(CultureInfo.InvariantCulture), out var line) || !Object(line, "excluded", out var excluded)) return null;
        double anchor = Number(line, "anchor"), death = Number(line, "kill");
        if (anchor > observed + 5 || death > observed + 5) return null;
        var result = new List<SpawnMapPoint>();
        var output = new Map(observed, anchor, death, result);
        if (!output.Current(now, latestDeath)) return null;
        foreach (var point in points.EnumerateArray())
        {
            if (point.ValueKind != JsonValueKind.Array || point.GetArrayLength() != 2 ||
                point[0].ValueKind != JsonValueKind.Number || point[1].ValueKind != JsonValueKind.Number ||
                !point[0].TryGetSingle(out float x) || !point[1].TryGetSingle(out float y) || x is not (> 0 and <= 100) || y is not (> 0 and <= 100)) throw new InvalidDataException("雀巢坐标无效");
            int id = result.Count + 1;
            string? reason = Text(excluded, id.ToString(CultureInfo.InvariantCulture));
            string status = reason switch { "A" => "雀巢 · A 怪占点", "B" => "雀巢 · B 怪占点", "kill" => "雀巢 · 上次死亡点", "manual" => "雀巢 · 手动排除", _ => "雀巢候选" };
            result.Add(new(key.Territory, key.World, key.Instance, map, id, x, y, status,
                reason == null ? SpawnPointKind.Remaining : SpawnPointKind.Excluded));
        }
        return output;
    }

    internal static Dictionary<string, Timer> Timers(JsonElement root, string dc, double now)
    {
        var result = new Dictionary<string, Timer>(StringComparer.Ordinal);
        if (!Current(root, dc, now, out var observed) || !Object(root, "worlds", out var worlds)) return result;
        foreach (var world in worlds.EnumerateObject())
        {
            if (world.Value.ValueKind != JsonValueKind.Object) continue;
            foreach (var hunt in world.Value.EnumerateObject())
            {
                if (hunt.Value.ValueKind != JsonValueKind.Object) continue;
                string key = hunt.Name + "|" + world.Name;
                foreach (var line in hunt.Value.EnumerateObject())
                {
                    if (!uint.TryParse(line.Name, NumberStyles.None, CultureInfo.InvariantCulture, out uint instance) || instance > 9) continue;
                    string? type = Text(line.Value, "anchorType");
                    double anchor = Number(line.Value, "anchor");
                    double death = Number(line.Value, "kill");
                    double opens = Number(line.Value, "start");
                    double ends = Number(line.Value, "end");
                    if (type is not ("kill" or "reboot") || anchor <= 0 || anchor > observed + 5 || opens < anchor || ends < opens ||
                        death < 0 || death > observed + 5 || (type == "kill" && (death <= 0 || Math.Abs(anchor - death) > 15))) continue;
                    // The board shows one row per world. Preserve the most recent line's cycle.
                    if (!result.TryGetValue(key, out var previous) || anchor > previous.Anchor ||
                        (anchor == previous.Anchor && opens > previous.OpensAt))
                        result[key] = new(observed, anchor, death, opens, ends, type == "reboot");
                }
            }
        }
        return result;
    }
}
