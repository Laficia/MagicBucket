using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SrankFlag;

// Only the website selects the upstream. Match a Nest window to its own line.
internal sealed record MainSiteTimers(double Observed, bool Nest, Dictionary<string, MainSiteTimers.Row> Rows)
{
    internal readonly record struct Row(double Anchor, bool Maintenance, double OpensAt = 0, double EndsAt = 0)
    {
        internal bool HasWindow => OpensAt > 0;

        internal (string State, double Eta, double Pct, double OpensAt) Gate(
            double observed, double now, double restart, double cd, double win, double[] mt)
        {
            if (Anchor <= 0 || !Fresh(observed, HasWindow, now)) return ("unknown", 0, 0, 0);
            if (HasWindow)
            {
                // A newer maintenance event invalidates the supplied window.
                if (restart > Anchor + 1) return ("unknown", 0, 0, 0);
                var exact = HuntWindowDisplay.CalculateWindow(OpensAt, EndsAt, now);
                return (exact.State, exact.Eta, exact.Pct, OpensAt);
            }
            bool maintenance = Maintenance || restart > Anchor;
            double start = Math.Max(Anchor, restart);
            double cooldown = maintenance && mt.Length >= 1 ? mt[0] : cd;
            double window = maintenance && mt.Length >= 2 ? mt[1] : win;
            var state = HuntWindowDisplay.Calculate(start, now, cooldown, window);
            return (state.State, state.Eta, state.Pct, HuntWindowDisplay.OpenAt(start, cooldown));
        }
    }

    internal static bool Fresh(double observed, bool nest, double now) =>
        observed > 0 && observed <= now + 5 && now - observed <= (nest ? 720 : 900);

    internal static async Task<MainSiteTimers> Fetch(HttpClient client, string dc, string[] worlds, string[] hunts, CancellationToken token)
    {
        if (!BearRefreshPolicy.UsesMainSite(dc)) throw new ArgumentException("未知大区", nameof(dc));
        string url = "https://119.29.119.179/api/live?dc=" + Uri.EscapeDataString(dc);
        using var response = await client.GetAsync(url, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
        return Parse(document.RootElement, dc, worlds, hunts, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    }

    internal static MainSiteTimers Parse(JsonElement root, string dc, string[] worlds, string[] hunts, double now)
    {
        if (!BearRefreshPolicy.UsesMainSite(dc) || Text(root, "dc") != dc)
            throw new InvalidDataException("主站数据大区不符");

        string? source = Text(root, "source");
        if (source == "unavailable") return new(0, false, new(StringComparer.Ordinal));
        bool nest = source == "nest";
        var status = Field(root, "trackerStatus");
        double generated = Number(root, "generated"), success = Number(status, "lastSuccessAt");
        var live = Field(root, "live");
        if (source is not ("tracker" or "nest") || Text(status, "state") is not ("ok" or "partial") ||
            !Fresh(generated, nest, now) || !Fresh(success, nest, now) || live.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("主站计时过期或格式异常");

        var result = new MainSiteTimers(Math.Min(generated, success), nest, new(StringComparer.Ordinal));
        var metadata = Field(root, "trackerMeta");
        foreach (var world in worlds)
        {
            var names = Field(live, world);
            if (names.ValueKind != JsonValueKind.Object) continue;
            var details = Field(metadata, world);
            foreach (var hunt in hunts)
            {
                var rows = Field(names, hunt);
                if (rows.ValueKind != JsonValueKind.Array) continue;
                Row latest = default;
                foreach (var row in rows.EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() < 3 ||
                        row[0].ValueKind != JsonValueKind.Number || !row[0].TryGetInt32(out int line) || line is < 0 or > 9 ||
                        row[2].ValueKind is not (JsonValueKind.True or JsonValueKind.False)) continue;
                    double anchor = Numeric(row[1]);
                    if (!(anchor > 0 && anchor <= generated + 5)) continue;
                    var candidate = new Row(anchor, row[2].GetBoolean());
                    if (nest) candidate = WithWindow(candidate, Field(details, hunt), line);
                    if (anchor > latest.Anchor || (anchor == latest.Anchor &&
                        (candidate.OpensAt > latest.OpensAt || !nest && candidate.Maintenance)))
                        latest = candidate;
                }
                // A missing window on the latest line must not revive an earlier cycle.
                if (latest.Anchor > 0 && (!nest || latest.HasWindow))
                    result.Rows[hunt + "|" + world] = latest;
            }
        }
        return result;
    }

    private static Row WithWindow(Row row, JsonElement metadata, int line)
    {
        if (metadata.ValueKind != JsonValueKind.Array) return row;
        foreach (var item in metadata.EnumerateArray())
        {
            if (Number(item, "line") != line || Text(item, "source") != "nest" ||
                Text(item, "anchorType") != (row.Maintenance ? "reboot" : "kill") ||
                Field(item, "isMaint").ValueKind != (row.Maintenance ? JsonValueKind.True : JsonValueKind.False)) continue;
            double death = Number(item, "lastDeathTime"), start = Number(item, "windowStart"), end = Number(item, "windowEnd");
            if (death >= 0 && death <= row.Anchor + 5 && (row.Maintenance || Math.Abs(death - row.Anchor) <= 5) &&
                start >= row.Anchor && end >= start)
                return row with { OpensAt = start, EndsAt = end };
        }
        return row;
    }

    private static JsonElement Field(JsonElement parent, string key) =>
        parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(key, out var value) ? value : default;
    private static string? Text(JsonElement parent, string key) =>
        Field(parent, key) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
    private static double Number(JsonElement parent, string key) => Numeric(Field(parent, key));
    private static double Numeric(JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double n) && double.IsFinite(n) ? n : double.NaN;
}
