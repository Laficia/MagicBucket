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
		internal bool UseNestTimer { get; set; }
		internal NestSource.Timer? NestTimer { get; set; }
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

	private DataFile? srankData;

	private const string LiveApi = "http://119.29.119.179/api/live?dc=";

	private readonly Dictionary<string, DateTime> lastBearFetchByDc = new(StringComparer.Ordinal);

	private static readonly Lazy<HttpClient> BearHttp = new Lazy<HttpClient>(() =>
	{
		HttpClient httpClient = new HttpClient();
		httpClient.Timeout = TimeSpan.FromSeconds(20L);
		httpClient.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120 Safari/537.36");
		httpClient.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://tracker.beartoolkit.com/srank");
		return httpClient;
	});
	private readonly Lazy<BearBulkClient> bearBulk = new(() => new());

	private bool pendingMainSiteRefresh;

	private DateTime lastPublicBearFetchUtc, publicBearFailureUntilUtc;
	private readonly Dictionary<string, DateTime> lastPublicBearFetchByDc = new(StringComparer.Ordinal);

	private bool bearFetching;
	private CancellationTokenSource? bearRequest;
	private int bearRequestGeneration;
	private bool bearNotify;

	private string bearStatus = "尚未拉取";

	private const string RestartApi = "http://119.29.119.179/api/restart";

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

	private (string State, double Eta, double Pct, double OpensAt) CalcState(HuntData h, WorldDeath world, long now)
	{
		double restart = MainSiteWorld(world.world) ? Volatile.Read(ref restartAt) : 0;
		double latest = Math.Max(world.lastDeath, restart);
		if (world.UseNestTimer)
		{
			if (world.NestTimer is { } timer && timer.Current(now))
			{
				if (!timer.HasNewerRecord(latest))
				{
					var gate = HuntWindowDisplay.CalculateWindow(timer.OpensAt, timer.EndsAt, now);
					return (gate.State, gate.Eta, gate.Pct, timer.OpensAt);
				}
			}
			else
			{
				string? dcName = PointDatacenter(world.world);
				if (dcName == null || !sonarKills.TryGetValue(dcName + "|" + h.en + "|" + world.world, out double sonar) ||
					!SpawnMapPoints.Fresh(sonar, now, 0, 86400)) return ("unknown", 0, 0, 0);
				latest = Math.Max(sonar, restart);
			}
		}
		if (latest <= 0) return ("unknown", 0, 0, 0);
		bool maintenance = (restart > 0 && restart == latest) || (world.isMaint && world.lastDeath == latest);
		double cooldown = maintenance && h.mt.Length >= 1 ? h.mt[0] : h.cd;
		double window = maintenance && h.mt.Length >= 2 ? h.mt[1] : h.win;
		var state = Calc(latest, now, cooldown, window);
		return (state.State, state.Eta, state.Pct, HuntWindowDisplay.OpenAt(latest, cooldown));
	}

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
			ApplyFilter(currentDc, file.data);
			MergeBearCache();
			ApplySonarKills();
			LoadTriggered();
			SweepTriggeredByDeath();
		}
		catch (Exception ex)
		{
			dataError = "读取 srank_data.json 失败：" + ex.Message;
			log.Error(ex, "[SrankFlag] 读取 srank_data.json 失败");
		}
	}

	private void SelectDc(string dc)
	{
		if (srankData?.dcs is not { Count: > 0 } list) return;
		var snapshotData = list.FirstOrDefault(x => x.dc == dc) ?? list[0];
		if (srankData.data != snapshotData)
		{
			if(bearFetching&&bearNotify)Print($"已取消 {currentDc} 的手动刷新（切换大区）。");
			bearNotify=false;
			CaptureFilter();
			srankData.data = snapshotData;
			currentDc = snapshotData.dc;
			ApplyFilter(snapshotData.dc, snapshotData);
			bearStatus = "尚未拉取";
			bearRequestGeneration++;
			bearRequest?.Cancel();
			bearRequest?.Dispose();
			bearRequest=null;
			bearFetching=false;
			pendingMainSiteRefresh = BearRefreshPolicy.UsesMainSite(currentDc);
			try
			{
				File.WriteAllText(Path.Combine(pluginDirectory, "dc.txt"), snapshotData.dc);
			}
			catch
			{
			}
			SavePrefs();
			if (pendingMainSiteRefresh)
			{
				bearStatus = "等待主站刷新";
				MaybeStartBearFetch(force: true);
			}
			else
			{
				bearStatus = "当前大区数据需手动刷新";
			}
			Print((currentDc == "豆豆柴") ? $"已切换到 {snapshotData.dc}（{snapshotData.worlds.Length} 个服 · {snapshotData.hunts.Length} 只 S）" : $"已切换到 {snapshotData.dc}（{snapshotData.worlds.Length} 个服 · {snapshotData.hunts.Length} 只 S）；该大区数据来自公开熊站，请点右上角「刷新」手动拉取");
		}
	}

	private long nextRefreshCheck;

	private void TickRefresh()
	{
		// Network polling uses seconds or minutes. Keep these closures off the per-frame path.
		long now = Environment.TickCount64;
		if (now < nextRefreshCheck) return;
		nextRefreshCheck = now + 500;
		if (BearRefreshPolicy.UsesMainSite(currentDc))
		{
			MaybeStartBearFetch(force: false);
			MaybeRefreshRestart(force: false);
		}
		MaybeStartPointsFetch(force: false);
		TickTriggeredSweep();
	}

	private void RefreshFromWindow()
	{
		if (srankData?.data == null) LoadSrankData();
		MaybeStartBearFetch(force: true, notify: true);
		MaybeStartPointsFetch(force: true);
		MaybeRefreshRestart(force: true);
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
				&& double.IsFinite(timestamp) && !token.IsCancellationRequested)
				Volatile.Write(ref restartAt, Math.Max(timestamp, 0));
		}
		catch (OperationCanceledException) when (token.IsCancellationRequested) { }
		catch (Exception ex)
		{
			log.Warning("[SrankFlag] 重启时间拉取失败，沿用上次值：" + ex.Message);
		}
	}

	private void MaybeStartBearFetch(bool force, bool notify = false, bool nestOnly = false)
	{
		if (bearFetching)
		{
			if (notify) Print($"{currentDc} 正在刷新，请稍候。");
			return;
		}
		var target = srankData?.data;
		if (target == null || target.hunts.Length == 0 || target.worlds.Length == 0)
		{
			if (notify) Print("暂无可刷新的狩猎数据。");
			return;
		}
		string dc = target.dc;
		bool mainSite = BearRefreshPolicy.UsesMainSite(dc);
		DateTime now = DateTime.UtcNow;
		bool sharedOnly = nestOnly || BearRefreshPolicy.UseSharedDuringBackoff(dc, force, now, publicBearFailureUntilUtc);
		if ((mainSite || sharedOnly) && !BearRefreshPolicy.CanStart(dc, force || (mainSite && pendingMainSiteRefresh), now - lastBearFetchByDc.GetValueOrDefault(dc)))
		{
			if (notify) Print("刷新间隔至少 10 秒，请稍后重试。");
			return;
		}
		if (!mainSite && !sharedOnly)
		{
			if (!force) return;
			DateTime next = BearRefreshPolicy.NextPublicRefresh(lastPublicBearFetchUtc,
				lastPublicBearFetchByDc.GetValueOrDefault(dc), publicBearFailureUntilUtc);
			if (now < next)
			{
				if (notify) Print($"公开熊站已启用访问间隔，请在 {Math.Ceiling((next - now).TotalSeconds)} 秒后刷新 {dc}。当前显示缓存。");
				return;
			}
			lastPublicBearFetchUtc = lastPublicBearFetchByDc[dc] = now;
		}

		bearRequest?.Dispose();
		var request = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
		request.CancelAfter(TimeSpan.FromSeconds(45));
		bearRequest = request;
		CancellationToken token = request.Token;
		int generation = ++bearRequestGeneration;
		bearFetching = true;
		bearNotify = notify;
		lastBearFetchByDc[dc] = now;
		pendingMainSiteRefresh = false;
		string origin = sharedOnly ? "雀巢" : mainSite ? "主站" : "公开熊站";
		bearStatus = origin + "加载中…";
		if (notify) Print($"开始刷新 {dc} · {origin}，完成后会提示。");
		log.Information($"[SrankFlag.Bear] 开始加载：{dc} · {origin}");

		var hunts = target.hunts.Select(hunt => hunt.en).Where(en => !string.IsNullOrWhiteSpace(en)).Distinct().ToArray();
		var elapsed = System.Diagnostics.Stopwatch.StartNew();
		_ = Task.Run(async () =>
		{
			var times = new Dictionary<string, double>(StringComparer.Ordinal);
			var maintenance = new Dictionary<string, double>(StringComparer.Ordinal);
			var traffic = new BearTraffic();
			Dictionary<string, NestSource.Timer>? nestTimers = null;
			string? error = null;
			bool failed = false;
			try
			{
				if (!sharedOnly && !mainSite)
				{
					using var bearTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
					bearTimeout.CancelAfter(TimeSpan.FromSeconds(30));
					var timers = await bearBulk.Value.FetchAsync(hunts, target.worlds, bearTimeout.Token, traffic).ConfigureAwait(false);
					foreach (var (key, timer) in timers)
					{
						times[key] = timer.Timestamp;
						if (timer.Maintenance) maintenance[key] = timer.Timestamp;
					}
				}
				else if (!sharedOnly)
				{
					using var response = await BearHttp.Value.GetAsync(LiveApi + Uri.EscapeDataString(dc), token).ConfigureAwait(false);
					response.EnsureSuccessStatusCode();
					using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
					var root = document.RootElement;
					if (BearRefreshPolicy.IsFreshMainSite(root, dc, DateTimeOffset.UtcNow.ToUnixTimeSeconds()) &&
						root.TryGetProperty("live", out var live) && live.ValueKind == JsonValueKind.Object)
					{
						foreach (var world in live.EnumerateObject())
						{
							if (!target.worlds.Contains(world.Name) || world.Value.ValueKind != JsonValueKind.Object) continue;
							foreach (var hunt in world.Value.EnumerateObject())
							{
								var latest = BearRefreshPolicy.MainSiteLatest(hunt.Value);
								if (latest.Timestamp <= 0) continue;
								string key = hunt.Name + "|" + world.Name;
								times[key] = latest.Timestamp;
								if (latest.Maintenance) maintenance[key] = latest.Timestamp;
							}
						}
					}
				}
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested)
			{
				error = "请求已取消或超时";
			}
			catch (Exception ex)
			{
				failed = true;
				error = ex is HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } ? "公开熊站限流" : ex.Message;
			}
			bool useNest = sharedOnly || !times.Values.Any(value => value > 0);
			if (useNest && !token.IsCancellationRequested)
			{
				origin = "雀巢";
				times.Clear();
				maintenance.Clear();
				try
				{
					using var document = await NestSource.Fetch(dc, token).ConfigureAwait(false);
					nestTimers = NestSource.Timers(document.RootElement, dc, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
					foreach (var (key, timer) in nestTimers)
						if (!timer.Maintenance) times[key] = timer.Death;
					if (nestTimers.Count > 0) error = null;
				}
				catch (OperationCanceledException) { error = "请求已取消或超时"; }
				catch (Exception) { error = "无法读取雀巢快照"; }
			}
			if (!cts.IsCancellationRequested)
			{
				_ = framework.RunOnTick(() =>
					{
						if (cts.IsCancellationRequested) return;
						if (!mainSite && !sharedOnly && failed)
						{
							TimeSpan cooldown = BearRefreshPolicy.PublicFailureInterval;
							if (traffic.RetryAfter > cooldown) cooldown = traffic.RetryAfter.Value;
							DateTime until = DateTime.UtcNow + cooldown;
							if (until > publicBearFailureUntilUtc) publicBearFailureUntilUtc = until;
						}
						if (!mainSite && !sharedOnly)
							log.Information($"[SrankFlag.Bear] 公开熊站用量：{dc} · 会话 GET {traffic.SessionRequests} · 批量 POST {traffic.TimerRequests} · 逐条 0 · 请求正文 {traffic.UploadBytes} B · 响应解压后正文 {traffic.DecodedBytes} B");
						if (generation != bearRequestGeneration) return;
						bearFetching = false;
						bearNotify = false;

						bool keepNestCache = useNest && nestTimers is not { Count: > 0 };
						long receivedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
						int cached = 0;
						foreach (var hunt in target.hunts)
							foreach (var world in hunt.worlds)
							{
								if (keepNestCache && world.UseNestTimer && world.NestTimer?.Current(receivedAt) == true)
								{
									cached++;
									continue;
								}
								world.UseNestTimer = useNest;
								world.NestTimer = nestTimers?.GetValueOrDefault(hunt.en + "|" + world.world);
							}
						if (times.Count > 0) ApplyBearResult(times, target, !useNest, maintenance,
							useNest ? HistorySource.Nest : mainSite ? HistorySource.MainSite : HistorySource.Bear);
						if (nestTimers is { Count: > 0 }) target.snapshot = nestTimers.Values.Max(timer => timer.Observed);
						InvalidateClassicMain();
						int records = useNest ? nestTimers?.Count ?? 0 : times.Values.Count(value => value > 0);
						bool partial = records > 0 && (useNest ? records : times.Count) < hunts.Length * target.worlds.Length;
						string missing = useNest ? " · 缺失项待确认" : " · 缺失项沿用缓存";
						bearStatus = cached > 0 ? $"{origin}刷新失败 · 沿用 {cached} 条有效缓存"
							: records == 0 ? $"{origin}暂无可用计时 · 开闸状态待确认"
							: $"{origin}已加载 {records} 条记录" + (partial ? missing : "");
						log.Information($"[SrankFlag.Bear] 加载结束：{dc} · {origin} · {records} 条 · {elapsed.ElapsedMilliseconds}ms" + (error == null ? "" : " · " + error));
						if (notify)
						{
							string outcome = cached > 0 ? $"刷新未取得新数据，沿用 {cached} 条有效缓存" : records == 0 ? "刷新未取得新数据" : partial ? "刷新部分完成" : "刷新完成";
							Print($"{outcome}：{dc} · {origin} · {records} 条有效记录 · 耗时 {elapsed.Elapsed.TotalSeconds:F1} 秒"
								+ (partial ? missing : "") + (error == null ? "" : " · " + error));
						}
						nativeHud?.ForceMainRefresh();
					});
			}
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

	private void ApplyBearResult(IReadOnlyDictionary<string, double> timers, SnapshotData target, bool authoritative,
		IReadOnlyDictionary<string, double> maintenance, HistorySource source)
	{
		using var historyBatch = history?.DeferWrites();
		using var triggerBatch = triggerWrites.Defer();
		var killed = new HashSet<string>(StringComparer.Ordinal);
		long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		int matched = 0;
		foreach (var hunt in target.hunts)
		{
			bool changed = false;
			foreach (var death in hunt.worlds)
			{
				string key = TrigKey(hunt.en, death.world);
				if (!timers.TryGetValue(key, out var reported) || !double.IsFinite(reported) || reported < 0) continue;
				matched++;
				sonarKills.TryGetValue(target.dc + "|" + key, out var sonar);
				double latest = BearRefreshPolicy.ResolveDeath(death.lastDeath, reported, sonar, authoritative);
				if (authoritative || latest == reported)
					death.isMaint = latest == reported && maintenance.TryGetValue(key, out var at) && at == latest;
				if (latest == death.lastDeath) continue;

				bool newer = latest > death.lastDeath;
				death.lastDeath = latest;
				changed = true;
				if (!newer || latest <= 0) continue;
				if (!death.isMaint) history?.Add(hunt.cn, death.world, hunt.map, HistoryEventType.Kill, source, latest);
				ClearTriggered(hunt.en, death.world, "击杀时间更新", latest);
				killed.Add(key);
			}
			if (changed)
			{
				double newest = hunt.worlds.Max(world => world.lastDeath);
				if (authoritative || newest > hunt.lastDeath) hunt.lastDeath = newest;
			}
		}
		if (matched > 0) target.snapshot = now;
		SaveBearCache();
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
		if (BearRefreshPolicy.UsesMainSite(target.dc)) ApplyRelayTriggered(killed);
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
