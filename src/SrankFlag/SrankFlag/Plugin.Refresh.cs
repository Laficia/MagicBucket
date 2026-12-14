using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SrankFlag;

public sealed partial class Plugin
{
	private sealed class SnapshotData
	{
		public string dc { get; set; } = "";

		public double snapshot { get; set; }
		internal bool Fetching;
		internal bool RefreshIncomplete;
		internal DateTime LastFetch;
		internal string RefreshStatus = "等待主站刷新";

		public string[] worlds { get; set; } = Array.Empty<string>();

		public HuntData[] hunts { get; set; } = Array.Empty<HuntData>();
	}

	private sealed class HuntData
	{
		public string en { get; set; } = "";

		public string cn { get; set; } = "";

		public string map { get; set; } = "";

		public string patch { get; set; } = "";

		public double cd { get; set; }

		public double win { get; set; }

		public double[] mt { get; set; } = new double[0];

		public bool counted { get; set; }

		public bool prob { get; set; }

		public string kind { get; set; } = "";

		public string[] tips { get; set; } = Array.Empty<string>();

		public double lastDeath { get; set; }

		public WorldDeath[] worlds { get; set; } = Array.Empty<WorldDeath>();
	}

	private sealed class WorldDeath
	{
		public string world { get; set; } = "";

		public double lastDeath { get; set; }
		public bool isMaint { get; set; }
		internal double VerifiedAt;
		internal MainSiteTimers.Row Timer;
	}

	private sealed class PointSet
	{
		public int[] ids { get; set; } = Array.Empty<int>();

		public float[][] pts { get; set; } = Array.Empty<float[]>();

		public int[] bm { get; set; } = Array.Empty<int>();

		public Dictionary<string, PointFlags> w { get; set; } = new Dictionary<string, PointFlags>();
	}

	private sealed class PointFlags
	{
		public int[] r { get; set; } = Array.Empty<int>();

		public int[] y { get; set; } = Array.Empty<int>();

		public int[] a { get; set; } = Array.Empty<int>();
	}

	private sealed class DataFile
	{
		public SnapshotData? data { get; set; }

		public List<SnapshotData> dcs { get; set; } = new List<SnapshotData>();

		public Dictionary<string, PointSet> points { get; set; } = new Dictionary<string, PointSet>();
	}

	private sealed record Pt(int Id, float X, float Y, char S);

	private sealed class LiveMap
	{
		public int version = -1;
		public int[] ids { get; set; } = Array.Empty<int>();

		public float[][] pts { get; set; } = Array.Empty<float[]>();

		public int[] bmob { get; set; } = Array.Empty<int>();
	}

	private static readonly Dictionary<string, double[]> MaintPairOverride = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase)
	{
		["Minhocao"] = new double[2] { 34.2, 4.8 },
		["Zona Seeker"] = new double[2] { 34.2, 3.6 }
	};

	private string dataError = "";

	private string currentDc = "";
	private string[] availableDcs = [];
	private string[] selectedDcs = [];
	private SnapshotData[] boardCenters = [];
	private string[] boardWorlds = [];
	private string boardFilterKey = "";
	private string BoardLabel => selectedDcs.Length <= 1 ? currentDc : selectedDcs.Length == availableDcs.Length ? "全部大区" : $"{selectedDcs.Length} 个大区";

	private DataFile? srankData;

	private static readonly Lazy<HttpClient> BearHttp = new(() =>
	{
		var client = new HttpClient(new SocketsHttpHandler
		{
			UseCookies = false,
			AllowAutoRedirect = false,
			AutomaticDecompression = DecompressionMethods.All
		}) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 8 * 1024 * 1024 };
		client.DefaultRequestHeaders.UserAgent.ParseAdd("SrankFlag/" + typeof(Plugin).Assembly.GetName().Version);
		return client;
	});

	private const string RestartApi = "https://119.29.119.179/api/restart";

	private double restartAt;

	private DateTime lastRestartFetch = DateTime.MinValue;

	private const string PointsSnapshotApi = "https://119.29.119.179/api/tracker-points/snapshot";

	private static readonly TimeSpan PointsInterval = TimeSpan.FromSeconds(60L);

	private static readonly TimeSpan PointsVerificationRetry = TimeSpan.FromSeconds(5);

	private readonly Dictionary<string, LiveMap> liveMaps = new Dictionary<string, LiveMap>(StringComparer.Ordinal);

	private JsonElement pointRoundTimers;

	private DateTime nextPointsFetch = DateTime.MinValue;

	private bool pointsFetching;

	private bool pointsVerificationRetried;

	private double pointsUpdatedAt;

	private bool pointsProbeLogged;

	private Task? restartRequest;

	private string BearCachePath => Path.Combine(pluginDirectory, "srank_live.json");

	private static bool HasSiteTimer(WorldDeath world, long now) =>
		world.Timer.Anchor > 0 && MainSiteTimers.Fresh(world.VerifiedAt, world.Timer.HasWindow, now);

	// Bundled data and legacy disk caches are history only, never proof of an open window.
	private (string State, double Eta, double Pct, double OpensAt) CalcState(HuntData h, WorldDeath world, long now) =>
		world.Timer.Gate(world.VerifiedAt, now, Volatile.Read(ref restartAt), h.cd, h.win, h.mt);

	private static void EnsureMaintPairs(SnapshotData center)
	{
		foreach (var hunt in center.hunts)
		{
			if (hunt.mt is { Length: >= 2 }) continue;
			hunt.mt = MaintPairOverride.TryGetValue(hunt.en, out var pair)
				? [.. pair]
				: [hunt.cd * 0.6, hunt.win * 0.6];
		}
	}

	private void LoadSrankData()
	{
		try
		{
			string text = Path.Combine(pluginDirectory, "srank_data.json");
			if (!File.Exists(text))
			{
				dataError = "找不到数据文件：" + text;
				log.Warning("[SrankFlag] 找不到数据文件 {0}", text);
				return;
			}
			var file = JsonSerializer.Deserialize<DataFile>(File.ReadAllText(text));
			if (file == null || (file.data == null && file.dcs.Count == 0))
			{
				dataError = "数据文件解析为空：" + text;
				return;
			}
			if (file.dcs.Count == 0 && file.data != null) file.dcs.Add(file.data);
			var centers = new Dictionary<string, SnapshotData>(StringComparer.Ordinal);
			foreach (var center in file.dcs)
			{
				EnsureMaintPairs(center);
				foreach (string world in center.worlds) centers.TryAdd(world, center);
			}

			string want = LoadDcPref();
			var selected = want.Length == 0 ? centers.GetValueOrDefault(CurrentWorldName())
				: file.dcs.FirstOrDefault(dc => dc.dc == want);
			file.data = selected ?? file.dcs[0];
			srankData = file;
			worldCenters = centers;
			currentDc = file.data.dc;
			dataError = "";
			if (file.data.snapshot <= 0)
				file.data.snapshot = new DateTimeOffset(File.GetLastWriteTimeUtc(text)).ToUnixTimeSeconds();
			availableDcs = file.dcs.Select(center => center.dc).Where(BearRefreshPolicy.UsesMainSite).Distinct().ToArray();
			if (availableDcs.Length == 0) throw new InvalidDataException("数据文件不含支持的大区");
			SetBoardCenters(file, BoardDcs.Restore(availableDcs, prefs.selectedDcs, currentDc));
			MergeBearCache();
			LoadSonarKills();
			LoadTriggered();
			SweepTriggeredByDeath();
		}
		catch (Exception ex)
		{
			dataError = "读取 srank_data.json 失败：" + ex.Message;
			log.Error(ex, "[SrankFlag] 读取 srank_data.json 失败");
		}
	}

	private void SetBoardCenters(DataFile file, string[] names)
	{
		selectedDcs = names;
		boardFilterKey = string.Join("+", names);
		boardCenters = file.dcs.Where(dc => names.Contains(dc.dc)).ToArray();
		boardWorlds = boardCenters.SelectMany(dc => dc.worlds).Distinct(StringComparer.Ordinal).ToArray();
		// Viewing several DCs never expands the automatic travel queue to other DCs.
		file.data = boardCenters.FirstOrDefault(dc => dc.dc == currentDc) ?? boardCenters.First();
		currentDc = file.data.dc;
		ApplyFilter();
		mainExpandedKey = mainSelectedKey = "";
		lastConditionBuildUtc = DateTime.MinValue;
	}

	private void SelectDc(string choice)
	{
		if (choice is "ALL" or "CURRENT") SelectBoard([choice]);
		else SelectBoard(BoardDcs.Toggle(availableDcs, selectedDcs, choice));
	}

	private void SelectBoard(string[] args)
	{
		if (srankData == null) return;
		var local = worldCenters.GetValueOrDefault(CurrentWorldName())?.dc;
		var names = BoardDcs.Parse(availableDcs, args, local);
		if (names.Length == 0)
		{
			Print(args.Length == 1 && args[0] is "CURRENT" or "本区" or "仅本区"
				? "暂时无法识别角色所在大区，已保留原选择。"
				: "用法：/水桶 dc 豆豆柴 莫古力，也可输入 /水桶 dc 全部 或 /水桶 dc 本区。");
			return;
		}
		if (names.SequenceEqual(selectedDcs)) return;
		CaptureFilter();
		SetBoardCenters(srankData, names);
		try { File.WriteAllText(Path.Combine(pluginDirectory, "dc.txt"), currentDc); }
		catch (Exception ex) { log.Debug(ex, "[SrankFlag] 无法写入旧版大区设置"); }
		SavePrefs();
		foreach (var center in boardCenters) MaybeStartBearFetch(force: true, center: center);
		MaybeFetchRelay(force: true);
		Print($"已选择 {string.Join("、", names)}（共 {boardWorlds.Length} 服）");
	}

	private void RefreshSelectedTimers(bool nestOnly = false)
	{
		foreach (var center in boardCenters)
			MaybeStartBearFetch(force: true, notify: true, nestOnly: nestOnly, center: center);
	}

	private long nextRefreshCheck, nextBackgroundCheck;

	private void TickRefresh()
	{
		// Network polling uses seconds or minutes. Keep these closures off the per-frame path.
		long now = Environment.TickCount64;
		if (now < nextRefreshCheck) return;
		nextRefreshCheck = now + 500;
		if (BearRefreshPolicy.UsesMainSite(currentDc))
		{
			foreach (var center in boardCenters) MaybeStartBearFetch(force: false, center: center);
			if (now >= nextBackgroundCheck)
			{
				nextBackgroundCheck = now + 5000;
				// A pinned condition or the in-game map can belong to a different DC.
				if (worldCenters.TryGetValue(CurrentWorldName(), out var local) && !boardCenters.Contains(local))
					MaybeStartBearFetch(force: false, center: local);
				if (prefs.watchedWorlds != null)
					foreach (var pins in prefs.watchedWorlds.Values)
						if (pins != null)
							foreach (string world in pins)
								if (!string.IsNullOrEmpty(world) && worldCenters.TryGetValue(world, out var pinned) && !boardCenters.Contains(pinned))
									MaybeStartBearFetch(force: false, center: pinned);
			}
			MaybeRefreshRestart(force: false);
		}
		MaybeStartPointsFetch(force: false);
		TickTriggeredSweep();
	}

	private void RefreshFromWindow()
	{
		if (srankData?.data == null) LoadSrankData();
		RefreshSelectedTimers();
		MaybeStartPointsFetch(force: true);
		MaybeRefreshRestart(force: true);
		MaybeFetchRelay(force: true);
		InvalidateClassicMain();
		nativeHud?.ForceMainRefresh();
	}

	private void MaybeRefreshRestart(bool force)
	{
		var now = DateTime.UtcNow;
		if (!BearRefreshPolicy.CanPoll(currentDc, restartRequest, now - lastRestartFetch,
			TimeSpan.FromSeconds(force ? 10 : 60))) return;
		lastRestartFetch = now;
		restartRequest = RefreshRestartAsync(cts.Token);
	}

	private async Task RefreshRestartAsync(CancellationToken token)
	{
		try
		{
			using var response = await BearHttp.Value.GetAsync(RestartApi, token).ConfigureAwait(false);
			if (!response.IsSuccessStatusCode) return;
			using var data = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
			if (data.RootElement.TryGetProperty("restartAt", out var value) && value.ValueKind == JsonValueKind.Number
				&& value.TryGetDouble(out var timestamp)
				&& double.IsFinite(timestamp) && timestamp >= 0 && timestamp <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 5
				&& !token.IsCancellationRequested)
				Volatile.Write(ref restartAt, Math.Max(timestamp, 0));
		}
		catch (OperationCanceledException) when (token.IsCancellationRequested) { }
		catch (Exception ex)
		{
			log.Warning("[SrankFlag] 重启时间拉取失败，沿用上次值：" + ex.Message);
		}
	}

	private void MaybeStartBearFetch(bool force, bool notify = false, bool nestOnly = false, SnapshotData? center = null)
	{
		var target = center ?? srankData?.data;
		if (target == null || target.hunts.Length == 0 || target.worlds.Length == 0 || !BearRefreshPolicy.UsesMainSite(target.dc))
		{
			if (notify) Print("暂无可刷新的狩猎数据。");
			return;
		}
		if (target.Fetching)
		{
			if (notify) Print($"{target.dc} 正在刷新，请稍候。");
			return;
		}
		var now = DateTime.UtcNow;
		if (!BearRefreshPolicy.CanStart(target.dc, force, now - target.LastFetch))
		{
			if (notify) Print("同一大区刷新间隔至少 10 秒，请稍后重试。");
			return;
		}

		target.Fetching = true;
		target.LastFetch = now;
		target.RefreshStatus = nestOnly ? "主站 · 雀巢加载中…" : "Srank 主站加载中…";
		if (notify) Print($"开始刷新 {target.dc} · {target.RefreshStatus}");
		var token = cts.Token;
		_ = Task.Run(async () =>
		{
			var elapsed = System.Diagnostics.Stopwatch.StartNew();
			MainSiteTimers? result = null;
			string? error = null;
			try
			{
				var hunts = target.hunts.Select(h => h.en).ToArray();
				if (nestOnly)
				{
					// Explicit /水桶 雀巢 also reads a snapshot hosted by Srank.
					using var document = await NestSource.Fetch(target.dc, token).ConfigureAwait(false);
					var timers = NestSource.Timers(document.RootElement, target.dc, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
					var rows = new Dictionary<string, MainSiteTimers.Row>(StringComparer.Ordinal);
					foreach (string world in target.worlds)
					foreach (string hunt in hunts)
					{
						string key = hunt + "|" + world;
						if (timers.TryGetValue(key, out var timer))
							rows[key] = new(timer.Anchor, timer.Maintenance, timer.OpensAt, timer.EndsAt);
					}
					if (rows.Count == 0) throw new InvalidDataException("暂无有效雀巢计时");
					result = new(timers.Values.First().Observed, true, rows);
				}
				else
				{
					result = await MainSiteTimers.Fetch(BearHttp.Value, target.dc, target.worlds, hunts, token).ConfigureAwait(false);
				}
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
			catch (OperationCanceledException) { error = "主站请求超时"; }
			catch (Exception ex) { error = ex.Message; }
			if (token.IsCancellationRequested) return;

			_ = framework.RunOnTick(() =>
			{
				// Every request belongs to its original DC, even after a rapid switch.
				if (token.IsCancellationRequested || srankData?.dcs.Contains(target) != true) return;
				target.Fetching = false;
				target.RefreshIncomplete = result == null || result.Rows.Count < target.worlds.Length * target.hunts.Length;
				string origin = nestOnly || result?.Nest == true ? "主站 · 雀巢" : "Srank 主站";
				if (result == null)
				{
					long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
					int cached = target.hunts.Sum(h => h.worlds.Count(w => HasSiteTimer(w, now)));
					target.RefreshStatus = origin + "刷新失败" + (cached > 0 ? $" · 沿用 {cached} 条有效缓存" : " · 待确认");
					log.Warning($"[SrankFlag] {target.dc} · {target.RefreshStatus} · {error}");
				}
				else
				{
					ApplyBearResult(result, target);
					int count = result.Rows.Count;
					int missing = target.hunts.Length * target.worlds.Length - count;
					target.RefreshStatus = count == 0 ? "主站暂无可用计时 · 待确认" :
						$"{origin} · {count} 条" + (missing > 0 ? $" · {missing} 条待确认" : "");
				}
				if (notify) Print($"{target.dc} · {target.RefreshStatus} · 耗时 {elapsed.Elapsed.TotalSeconds:F1} 秒");
				InvalidateClassicMain();
				lastConditionBuildUtc = DateTime.MinValue;
				nativeHud?.ForceMainRefresh();
			});
		});
	}

	private void MaybeStartPointsFetch(bool force)
	{
		if (!force && !huntPointMapOpen && (!mainWindowOpen || mainExpandedKey.Length == 0)) return;
		var now = DateTime.UtcNow;
		if (pointsFetching || now < nextPointsFetch) return;
		var datacenters = worldCenters;
		if (datacenters.Count == 0) return;
		var token = cts.Token;
		pointsFetching = true;
		nextPointsFetch = now + PointsInterval;
		_ = Task.Run(async () =>
		{
			var maps = new Dictionary<string, LiveMap>(StringComparer.Ordinal);
			var observations = new Dictionary<(string World, string Hunt, uint Line), PointMapObservation>();
			JsonElement roundTimers = default;
			double verifiedAt = 0;
			bool waitingForVerification = false;
			try
			{
				using var response = await BearHttp.Value.GetAsync(PointsSnapshotApi, token).ConfigureAwait(false);
				response.EnsureSuccessStatusCode();
				using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
				var root = document.RootElement;
				verifiedAt = SpawnMapPoints.VerifiedAt(root, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
				if (root.TryGetProperty("timers", out var timers) && timers.ValueKind == JsonValueKind.Object) roundTimers = timers.Clone();
				if (root.TryGetProperty("maps", out var geometries) && geometries.ValueKind == JsonValueKind.Object)
					foreach (var item in geometries.EnumerateObject())
					{
						var data = item.Value;
						if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("version", out var version) ||
							version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var ver) ||
							!data.TryGetProperty("pointIds", out var ids) || !data.TryGetProperty("pts", out var coordinates) ||
							!data.TryGetProperty("bmob", out var bmob)) continue;
						var map = new LiveMap { version = ver, ids = ReadInts(ids), pts = ReadPts(coordinates), bmob = ReadInts(bmob) };
						if (map.ids.Length > 0 && map.ids.Length == map.pts.Length) maps[item.Name] = map;
					}
				if (root.TryGetProperty("rows", out var rows) && rows.ValueKind == JsonValueKind.Array)
					foreach (var row in rows.EnumerateArray())
					{
						if (row.ValueKind != JsonValueKind.Object || !row.TryGetProperty("world", out var world) ||
							world.ValueKind != JsonValueKind.String || !datacenters.TryGetValue(world.GetString()!, out var center) ||
							!row.TryGetProperty("hunt", out var hunt) || hunt.ValueKind != JsonValueKind.String) continue;
						string en = hunt.GetString()!;
						if (SpawnMapPoints.SiteInstance(row, en) is { } line && maps.TryGetValue(en, out var geometry) &&
							SpawnMapPoints.ParseObservation(row, world.GetString()!, en, line, geometry.version, geometry.ids, center.dc) is { } observation)
							observations[(world.GetString()!, en, line)] = observation;
					}
				waitingForVerification = verifiedAt == 0 && maps.Count > 0 &&
					root.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.String &&
					source.GetString() == "tracker";
			}
			catch (Exception ex) when (!cts.IsCancellationRequested) { verifiedAt = 0; log.Debug(ex, "[魔法水桶] 熊站排点快照暂不可用"); }
			catch (OperationCanceledException) { return; }
			if (cts.IsCancellationRequested) return;
			_ = framework.RunOnTick(() =>
			{
				pointsFetching = false;
				if (cts.IsCancellationRequested) return;
				if (maps.Count > 0)
				{
					liveMaps.Clear();
					foreach (var (hunt, geometry) in maps) liveMaps[hunt] = geometry;
					pointMapObservations = observations;
				}
				pointRoundTimers = roundTimers;
				pointsUpdatedAt = verifiedAt;
				if (verifiedAt > 0) pointsVerificationRetried = false;
				else if (waitingForVerification && !pointsVerificationRetried)
				{
					pointsVerificationRetried = true;
					nextPointsFetch = DateTime.UtcNow + PointsVerificationRetry;
				}
				if (!pointsProbeLogged && verifiedAt > 0)
				{
					pointsProbeLogged = true;
					log.Info($"[SrankFlag] 实时排点已接入：{liveMaps.Count} 张图 / {pointMapObservations.Count} 条服·线");
				}
				RefreshPointViews();
			});
		});
	}

	private static int[] ReadInts(JsonElement e)
	{
		if (e.ValueKind != JsonValueKind.Array)
		{
			return Array.Empty<int>();
		}
		List<int> list = new List<int>();
		foreach (JsonElement item in e.EnumerateArray())
		{
			if (item.ValueKind == JsonValueKind.Number)
			{
				list.Add(item.GetInt32());
			}
		}
		return list.ToArray();
	}

	private static float[][] ReadPts(JsonElement e)
	{
		if (e.ValueKind != JsonValueKind.Array)
		{
			return Array.Empty<float[]>();
		}
		List<float[]> list = new List<float[]>();
		foreach (JsonElement item in e.EnumerateArray())
		{
			if (item.ValueKind != JsonValueKind.Array)
			{
				continue;
			}
			JsonElement.ArrayEnumerator arrayEnumerator2 = item.EnumerateArray();
			if (arrayEnumerator2.MoveNext())
			{
				float single = arrayEnumerator2.Current.GetSingle();
				if (arrayEnumerator2.MoveNext())
				{
					list.Add(new float[2]
					{
						single,
						arrayEnumerator2.Current.GetSingle()
					});
				}
			}
		}
		return list.ToArray();
	}

	private void ApplyBearResult(MainSiteTimers timers, SnapshotData target)
	{
		using var historyBatch = history?.DeferWrites();
		using var triggerBatch = triggerWrites.Defer();
		var source = timers.Nest ? HistorySource.Nest : HistorySource.MainSite;
		long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		bool dirty = false;
		foreach (var hunt in target.hunts)
		{
			bool changed = false;
			foreach (var death in hunt.worlds)
			{
				string key = TrigKey(hunt.en, death.world);
				if (!timers.Rows.TryGetValue(key, out var row))
				{
					// A partial or unavailable snapshot must not turn missing rows green.
					death.VerifiedAt = 0;
					death.Timer = default;
					continue;
				}
				death.Timer = row;
				death.VerifiedAt = timers.Observed;
				if (death.lastDeath == row.Anchor && death.isMaint == row.Maintenance) continue;
				bool newer = row.Anchor > death.lastDeath;
				death.lastDeath = row.Anchor;
				death.isMaint = row.Maintenance;
				changed = true;
				if (!newer) continue;
				if (!row.Maintenance) history?.Add(hunt.cn, death.world, hunt.map, HistoryEventType.Kill, source, row.Anchor);
				ClearTriggered(hunt.en, death.world, row.Maintenance ? "维护时间更新" : "击杀时间更新", row.Anchor);
			}
			if (changed)
			{
				hunt.lastDeath = hunt.worlds.Max(world => world.lastDeath);
				dirty = true;
			}
		}
		if (timers.Rows.Count > 0) target.snapshot = timers.Observed;
		if (dirty) SaveBearCache();
		if (history != null)
		{
			foreach (var hunt in target.hunts)
			foreach (var death in hunt.worlds)
			{
				var gate = CalcState(hunt, death, now);
				if (gate.State == "unknown") continue;
				history.NoteOpenState(target.dc + "|" + hunt.en + "|" + death.world, gate.State == "open",
					hunt.cn, death.world, hunt.map, gate.OpensAt, source);
			}
		}
		SweepTriggeredByDeath();
		ApplyRelayTriggered();
		nativeHud?.ForceHistoryRefresh();
	}

	private static (string State, double Eta, double Pct) Calc(double lastDeath, double now, double cdH = 0.0, double winH = 0.0)
	{
		return HuntWindowDisplay.Calculate(lastDeath,now,cdH,winH);
	}

	private static string Dur(double sec)
	{
		long num = Math.Max(0L, (long)sec);
		long num2 = num / 86400;
		long num3 = num % 86400 / 3600;
		long value = num % 3600 / 60;
		if (num2 <= 0)
		{
			if (num3 > 0)
			{
				return $"{num3}h{value:00}m";
			}
			return $"{value}m";
		}
		return $"{num2}d{num3:00}h";
	}
}
