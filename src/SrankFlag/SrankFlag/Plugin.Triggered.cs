using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SrankFlag;

public sealed partial class Plugin
{
	private enum MainTriggerMode
	{
		Enabled,
		Disabled
	}

	private sealed class TriggeredFile
	{
		public int v { get; set; } = 8;

		public string mainMode { get; set; } = "on";

		public Dictionary<string, double> items { get; set; } = new Dictionary<string, double>(StringComparer.Ordinal);

		public Dictionary<string, double> floors { get; set; } = new Dictionary<string, double>(StringComparer.Ordinal);

		public Dictionary<string, double> killed { get; set; } = new Dictionary<string, double>(StringComparer.Ordinal);

		public Dictionary<string, double> seen { get; set; } = new Dictionary<string, double>(StringComparer.Ordinal);

		public Dictionary<string, string> src { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
	}

	private readonly BatchedSave triggerWrites;

	private const string TriggeredCacheFile = "srank_triggered.json";

	private const string RelayApi = "https://119.29.119.179/srank/bot_relay.json";

	private MainTriggerMode mainTriggerMode;

	private static readonly TimeSpan RelayInterval = TimeSpan.FromSeconds(60);

	private static readonly TimeSpan ManualRelayInterval = TimeSpan.FromSeconds(10);

	private static readonly TimeSpan TriggeredTimeout = TimeSpan.FromMinutes(10L);

	private static readonly TimeSpan TriggeredSweepInterval = TimeSpan.FromSeconds(30L);

	private DateTime lastTriggeredSweepUtc = DateTime.MinValue;

	private const string SourceRelay = "relay";

	private const string SourceSonar = "sonar";

	private HuntBoard? huntBoard;

	private DateTime lastRelayFetch = DateTime.MinValue;

	private Task? relayRequest;


	private string relayStatus = "看板未同步";

	private readonly Dictionary<string, double> triggeredMonsters = new Dictionary<string, double>(StringComparer.Ordinal);

	private readonly Dictionary<string, double> triggeredFloor = new Dictionary<string, double>(StringComparer.Ordinal);

	private readonly Dictionary<string, string> triggeredSource = new Dictionary<string, string>(StringComparer.Ordinal);

	private readonly Dictionary<string, double> triggeredSeen = new Dictionary<string, double>(StringComparer.Ordinal);

	private readonly Dictionary<string, double> killedWatermark = new Dictionary<string, double>(StringComparer.Ordinal);

	private bool triggeredLoaded;

	private string TriggeredCachePath => Path.Combine(pluginDirectory, TriggeredCacheFile);

	internal static string TrigKey(string en, string world)
	{
		return en + "|" + world;
	}

	private static string MainModeText(MainTriggerMode m)
	{
		if (m != MainTriggerMode.Disabled)
		{
			return "on";
		}
		return "off";
	}

	private static string SourceText(string? src)
	{
		if (src == SourceSonar)
		{
			return "Sonar出生";
		}
		return "看板在场";
	}

	private static bool IsMainSide(string? src)
	{
		return !string.Equals(src, "sonar", StringComparison.Ordinal);
	}

	private void LoadTriggered()
	{
		if (triggeredLoaded)
		{
			return;
		}
		triggeredLoaded = true;
		try
		{
			if (!File.Exists(TriggeredCachePath))
			{
				return;
			}
			var triggeredFile = JsonSerializer.Deserialize<TriggeredFile>(File.ReadAllText(TriggeredCachePath));
			if (triggeredFile == null)
			{
				return;
			}
			mainTriggerMode = (((triggeredFile.mainMode ?? "").Trim().ToLowerInvariant() == "off") ? MainTriggerMode.Disabled : MainTriggerMode.Enabled);
			if (triggeredFile.items != null)
			{
				foreach (KeyValuePair<string, double> item in triggeredFile.items)
				{
					if (item.Key.Length != 0 && !(item.Value <= 0.0))
					{
						triggeredMonsters[item.Key] = item.Value;
						triggeredFloor[item.Key] = ((triggeredFile.floors != null && triggeredFile.floors.TryGetValue(item.Key, out var value)) ? value : item.Value);
						triggeredSource[item.Key] = ((triggeredFile.src != null && triggeredFile.src.TryGetValue(item.Key, out var value2) && string.Equals(value2, "sonar", StringComparison.Ordinal)) ? "sonar" : "relay");
						triggeredSeen[item.Key] = ((triggeredFile.seen != null && triggeredFile.seen.TryGetValue(item.Key, out var value3)) ? value3 : item.Value);
					}
				}
			}
			if (triggeredFile.killed == null)
			{
				return;
			}
			foreach (KeyValuePair<string, double> item2 in triggeredFile.killed)
			{
				if (item2.Key.Length > 0 && item2.Value > 0.0)
				{
					killedWatermark[item2.Key] = item2.Value;
				}
			}
		}
		catch (Exception ex)
		{
			log.Warning("[SrankFlag.Trigger] 读黑名单失败：" + ex.Message);
		}
	}

	private void SaveTriggered()
	{
		try
		{
			TriggeredFile value = new TriggeredFile
			{
				v = 8,
				mainMode = MainModeText(mainTriggerMode),
				items = triggeredMonsters,
				floors = triggeredFloor,
				killed = killedWatermark,
				seen = triggeredSeen,
				src = triggeredSource
			};
			File.WriteAllText(TriggeredCachePath, JsonSerializer.Serialize(value, PrettyJson));
		}
		catch (Exception ex)
		{
			log.Warning("[SrankFlag.Trigger] 写黑名单失败：" + ex.Message);
		}
	}

	internal bool IsTriggered(string en, string world)
	{
		if (en.Length == 0 || world.Length == 0)
		{
			return false;
		}
		LoadTriggered();
		string key = TrigKey(en, world);
		if (!triggeredMonsters.ContainsKey(key)) return false;
		if (!IsMainSide(triggeredSource.GetValueOrDefault(key))) return true;
		return mainTriggerMode == MainTriggerMode.Enabled && MainSiteWorld(world)
			&& HuntBoard.Recent(triggeredSeen.GetValueOrDefault(key), DateTimeOffset.UtcNow.ToUnixTimeSeconds());
	}

	private bool MarkTriggered(string en, string world, double deathFloor, double at, string reason, string source)
	{
		if (en.Length == 0 || world.Length == 0)
		{
			return false;
		}
		LoadTriggered();
		string key = TrigKey(en, world);
		double num = ((at > 0.0) ? at : ((double)DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
		if (triggeredMonsters.ContainsKey(key))
		{
			triggeredSeen[key] = Math.Max(triggeredSeen.GetValueOrDefault(key), num);
			if (source == SourceSonar && triggeredSource.GetValueOrDefault(key) != SourceSonar)
			{
				triggeredSource[key] = SourceSonar;
				triggerWrites.Request();
			}
			return false;
		}
		triggeredMonsters[key] = num;
		triggeredFloor[key] = ((deathFloor > 0.0) ? deathFloor : 0.0);
		triggeredSource[key] = source;
		triggeredSeen[key] = num;
		triggerWrites.Request();
		log.Information($"[SrankFlag.Trigger] 拉黑 {world} · {en}（{reason}，{source}，解锁水位 {deathFloor:F0}）");
		nativeHud?.ForceMainRefresh();
		return true;
	}

	private bool ClearTriggered(string en, string world, string reason, double killedAt = 0.0, string? onlyIfSource = null)
	{
		if (en.Length == 0 || world.Length == 0)
		{
			return false;
		}
		LoadTriggered();
		string key = TrigKey(en, world);
		if (onlyIfSource != null && triggeredSource.TryGetValue(key, out var value) && !string.Equals(value, onlyIfSource, StringComparison.Ordinal))
		{
			return false;
		}
		bool flag = triggeredMonsters.Remove(key);
		bool flag2 = triggeredFloor.Remove(key);
		triggeredSource.Remove(key);
		triggeredSeen.Remove(key);
		bool flag3 = false;
		if (killedAt > 0.0)
		{
			killedWatermark.TryGetValue(key, out var value2);
			if (killedAt > value2)
			{
				killedWatermark[key] = killedAt;
				flag3 = true;
			}
		}
		if (!flag && !flag2 && !flag3)
		{
			return false;
		}
		triggerWrites.Request();
		if (flag)
		{
			log.Information($"[SrankFlag.Trigger] 解锁 {world} · {en}（{reason}）");
			nativeHud?.ForceMainRefresh();
		}
		return flag;
	}

	private void SeedKilledWatermarkFromKnownDeaths()
	{
		var list = srankData?.dcs;
		if (list == null || list.Count <= 0)
		{
			return;
		}
		foreach (SnapshotData item in list)
		{
			HuntData[] hunts = item.hunts;
			foreach (HuntData huntData in hunts)
			{
				WorldDeath[] worlds = huntData.worlds;
				foreach (WorldDeath worldDeath in worlds)
				{
					if (!(worldDeath.lastDeath <= 0.0))
					{
						string key = TrigKey(huntData.en, worldDeath.world);
						killedWatermark.TryGetValue(key, out var value);
						if (worldDeath.lastDeath > value)
						{
							killedWatermark[key] = worldDeath.lastDeath;
						}
					}
				}
			}
		}
	}

	private void SweepTriggeredByDeath()
	{
		if (triggeredMonsters.Count == 0)
		{
			return;
		}
		var list = srankData?.dcs;
		if (list == null || list.Count <= 0)
		{
			return;
		}
		List<(string, double)>? list2 = null;
		long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		foreach (SnapshotData item in list)
		{
			HuntData[] hunts = item.hunts;
			foreach (HuntData huntData in hunts)
			{
				WorldDeath[] worlds = huntData.worlds;
				foreach (WorldDeath worldDeath in worlds)
				{
					string text = TrigKey(huntData.en, worldDeath.world);
					if (triggeredMonsters.ContainsKey(text))
					{
						if (!HasSiteTimer(worldDeath, now)) continue;
						triggeredFloor.TryGetValue(text, out var value);
						if (!(worldDeath.lastDeath <= 0.0) && !(worldDeath.lastDeath <= value))
						{
							(list2 ?? (list2 = new List<(string, double)>())).Add((text, worldDeath.lastDeath));
						}
					}
				}
			}
		}
		if (list2 == null)
		{
			return;
		}
		foreach (var (key, num) in list2)
		{
			triggeredMonsters.Remove(key);
			triggeredFloor.Remove(key);
			triggeredSource.Remove(key);
			triggeredSeen.Remove(key);
			killedWatermark.TryGetValue(key, out var value2);
			if (num > value2)
			{
				killedWatermark[key] = num;
			}
		}
		triggerWrites.Request();
		log.Information($"[SrankFlag.Trigger] 击杀时间越过水位，解锁 {list2.Count} 只");
		nativeHud?.ForceMainRefresh();
	}

	private void MaybeFetchRelay(bool force)
	{
		var now = DateTime.UtcNow;
		if (!BearRefreshPolicy.CanPoll(currentDc, relayRequest, now - lastRelayFetch, force ? ManualRelayInterval : RelayInterval)) return;
		lastRelayFetch = now;
		// The Task is also the in-flight marker. All return paths, including HTTP errors, release it.
		relayRequest = FetchRelayAsync(cts.Token);
	}

	private async Task FetchRelayAsync(CancellationToken token)
	{
		try
		{
			using var resp = await BearHttp.Value.GetAsync(RelayApi, token).ConfigureAwait(false);
			if (!resp.IsSuccessStatusCode)
			{
				relayStatus = $"看板拉取失败 HTTP {(int)resp.StatusCode}";
				return;
			}
			using JsonDocument jsonDocument = JsonDocument.Parse(await resp.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
			var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
			var board = HuntBoard.Parse(jsonDocument.RootElement, MainSiteWorld, now);
			if (board == null)
			{
				relayStatus = "看板返回格式异常";
				return;
			}
			if (token.IsCancellationRequested) return;
			await framework.RunOnTick(() =>
			{
				if (token.IsCancellationRequested) return;
				if (board.GeneratedAt > 0 && huntBoard?.GeneratedAt > board.GeneratedAt)
				{
					relayStatus = "忽略较旧的看板快照";
					return;
				}
				huntBoard = board;
				relayStatus = $"看板已同步 {board.WorldCount} 服 / {board.Entries.Count} 条 · {DateTime.Now:HH:mm}";
				ApplyRelayTriggered();
			}).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (token.IsCancellationRequested) { }
		catch (Exception ex)
		{
			relayStatus = "看板拉取异常：" + ex.Message;
			log.Warning("[SrankFlag.Trigger] 看板 relay 拉取失败：" + ex.Message);
		}
	}

	private double DeathOf(string en, string world, long now)
	{
		if (!worldCenters.TryGetValue(world, out var center)) return 0;
		foreach (var hunt in center.hunts)
			if (hunt.en == en)
				foreach (var death in hunt.worlds)
					if (death.world == world)
						return HasSiteTimer(death, now) ? death.Timer.Anchor : 0;
		return 0;
	}

	private void ApplyRelayTriggered()
	{
		using var batch = triggerWrites.Defer();
		LoadTriggered();
		if (mainTriggerMode == MainTriggerMode.Disabled)
		{
			ReleaseAllMainSide("看板源已关闭");
			return;
		}
		long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		if (huntBoard is not { } board || !board.Current(now)) return;
		var present = new HashSet<string>(StringComparer.Ordinal);
		int added = 0;
		foreach (var entry in board.Entries)
		{
			string key = TrigKey(entry.Hunt, entry.World);
			if (entry.Expired(now)) continue;
			double death = DeathOf(entry.Hunt, entry.World, now);
			if (death <= 0)
			{
				// The global relay contains recent kills too. Wait for this world's timer
				// without letting repeated relay polls renew an unverified lock.
				if (triggeredMonsters.GetValueOrDefault(key) == entry.SpawnedAt &&
					HuntBoard.Recent(triggeredSeen.GetValueOrDefault(key), now)) present.Add(key);
				continue;
			}
			if (entry.Killed(death)) continue;
			present.Add(key);
			if (MarkTriggered(entry.Hunt, entry.World, death, entry.SpawnedAt, "看板显示已触发（当前在场）", SourceRelay)) added++;
			// Rechecking a cached snapshot must not extend the lifetime of a stale lock.
			triggeredSeen[key] = Math.Max(triggeredSeen.GetValueOrDefault(key), board.ObservedAt);
		}
		int released = ReleaseAllMainSide("看板已不再显示该怪在场", present);
		if (added > 0 || released > 0)
			log.Information($"[SrankFlag.Trigger] 看板同步：新增 {added} 只 / 放行 {released} 只，当前共 {triggeredMonsters.Count} 只（看板在场 {present.Count}）");
	}

	private int ReleaseAllMainSide(string reason, HashSet<string>? keep = null)
	{
		using var batch = triggerWrites.Defer();
		int count = 0;
		foreach (string key in triggeredMonsters.Keys.ToArray())
		{
			if (keep?.Contains(key) == true || !IsMainSide(triggeredSource.GetValueOrDefault(key))) continue;
			var parts = key.Split('|', 2);
			if (parts.Length == 2 && ClearTriggered(parts[0], parts[1], reason)) count++;
		}
		return count;
	}

	private void SweepStaleByTimeout()
	{
		if (triggeredMonsters.Count == 0) return;
		long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		bool boardCurrent = huntBoard?.Current(now) == true;
		List<string> list = triggeredMonsters.Keys.Where(key =>
			IsMainSide(triggeredSource.GetValueOrDefault(key))
				? !HuntBoard.Recent(triggeredSeen.GetValueOrDefault(key), now)
				: !boardCurrent && now - triggeredSeen.GetValueOrDefault(key) > TriggeredTimeout.TotalSeconds).ToList();
		if (list.Count == 0)
		{
			return;
		}
		foreach (string item in list)
		{
			triggeredMonsters.Remove(item);
			triggeredFloor.Remove(item);
			triggeredSource.Remove(item);
			triggeredSeen.Remove(item);
		}
		triggerWrites.Request();
		log.Warning($"[SrankFlag.Trigger] 看板数据陈旧，超时兜底解锁 {list.Count} 只");
		nativeHud?.ForceMainRefresh();
	}

	private void TickTriggeredSweep()
	{
		MaybeFetchRelay(force: false);
		if (!(DateTime.UtcNow - lastTriggeredSweepUtc < TriggeredSweepInterval))
		{
			lastTriggeredSweepUtc = DateTime.UtcNow;
			try
			{
				ApplyRelayTriggered();
			}
			catch (Exception ex)
			{
				log.Warning("[SrankFlag.Trigger] 看板同步失败：" + ex.Message);
			}
			try
			{
				SweepStaleByTimeout();
			}
			catch (Exception ex2)
			{
				log.Warning("[SrankFlag.Trigger] 超时兜底失败：" + ex2.Message);
			}
		}
	}

	private void TriggerCommand(string[] parts)
	{
		LoadTriggered();
		switch ((parts.Length > 1) ? parts[1].ToLowerInvariant() : "")
		{
		case "main":
		case "stuck":
		{
			string text = ((parts.Length > 2) ? parts[2].ToLowerInvariant() : "");
			mainTriggerMode = ((text == "off") ? MainTriggerMode.Disabled : MainTriggerMode.Enabled);
			triggerWrites.Request();
			string value = ((mainTriggerMode == MainTriggerMode.Disabled) ? "关闭：主站/看板不再参与判定，只认 Sonar 出生播报" : "开启：跟看板「已触发（当前在场）」完全一致（默认）");
			ApplyRelayTriggered();
			Print($"看板源 = {MainModeText(mainTriggerMode)}（{value}）。看板每分钟同步一次，/水桶 trigger scan 可查看对账结果。");
			return;
		}
		case "scan":
			PrintTriggerScan();
			return;
		case "clear":
		{
			int count = triggeredMonsters.Count;
			triggeredMonsters.Clear();
			triggeredFloor.Clear();
			triggeredSource.Clear();
			triggeredSeen.Clear();
			SeedKilledWatermarkFromKnownDeaths();
			triggerWrites.Request();
			nativeHud?.ForceMainRefresh();
			Print($"已清空「已被触发」黑名单（{count} 条）。看板仍显示在场的 S 会在下次同步时重新标红。");
			return;
		}
		}
		Print($"— 已被他人触发的 S — 共 {triggeredMonsters.Count} 条（看板 {MainModeText(mainTriggerMode)} · {relayStatus}）");
		if (triggeredMonsters.Count == 0)
		{
			Print("当前没有拉黑任何 S。/水桶 trigger scan 可与看板对账。");
			return;
		}
		foreach (KeyValuePair<string, double> item in triggeredMonsters.OrderByDescending((KeyValuePair<string, double> x) => x.Value).Take(12))
		{
			string value2 = DateTimeOffset.FromUnixTimeSeconds((long)item.Value).ToLocalTime().ToString("MM-dd HH:mm:ss");
			string[] array = item.Key.Split('|');
			triggeredSource.TryGetValue(item.Key, out var value3);
			Print($"  {value2}  {((array.Length > 1) ? array[1] : "")} · {((array.Length != 0) ? array[0] : item.Key)}（{SourceText(value3)}）");
		}
		if (triggeredMonsters.Count > 12)
		{
			Print($"  …另有 {triggeredMonsters.Count - 12} 条");
		}
	}

	private void PrintTriggerScan()
	{
		Print($"— 看板「已触发（当前在场）」对账（{DateTime.Now:HH:mm:ss}，只读）—");
		long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
		Print("  " + relayStatus);
		var sources = triggeredMonsters.Keys.GroupBy(key => SourceText(triggeredSource.GetValueOrDefault(key)))
			.Select(group => $"{group.Key} {group.Count()}");
		Print($"  本地黑名单 {triggeredMonsters.Count} 只 " + string.Join(" · ", sources));
		if (huntBoard is not { } board || !board.Current(now))
		{
			Print("  暂无有效看板数据，跳过对账。");
			return;
		}
		var expect = new HashSet<string>(StringComparer.Ordinal);
		var pending = new HashSet<string>(StringComparer.Ordinal);
		int expired = 0, killed = 0;
		foreach (var entry in board.Entries)
		{
			if (entry.Expired(now)) { expired++; continue; }
			double death = DeathOf(entry.Hunt, entry.World, now);
			if (death <= 0) pending.Add(TrigKey(entry.Hunt, entry.World));
			else if (entry.Killed(death)) killed++;
			else expect.Add(TrigKey(entry.Hunt, entry.World));
		}
		string age = board.GeneratedAt > 0 ? $"快照生成 {Math.Round((now - board.GeneratedAt) / 60)} 分钟前 · " : "";
		Print($"  {age}看板共 {board.Entries.Count} 条 · 超 20h 过期 {expired} · 计时待确认 {pending.Count} · 已击杀 {killed} · 在场 {expect.Count} 只");
		List<string> list = expect.Where((string k) => !triggeredMonsters.ContainsKey(k)).ToList();
		List<string> list2 = triggeredMonsters.Keys.Where(k => !pending.Contains(k) && !expect.Contains(k) && IsMainSide(triggeredSource.GetValueOrDefault(k))).ToList();
		Print($"  对账：看板在场但未锁 {list.Count} 只 · 看板不在场却锁着 {list2.Count} 只" + ((list.Count == 0 && list2.Count == 0) ? "（完全一致）" : ""));
		foreach (string item5 in list.Take(3))
		{
			Print("   · 待锁 " + item5);
		}
		foreach (string item6 in list2.Take(3))
		{
			Print("   · 待放 " + item6);
		}
	}
}
